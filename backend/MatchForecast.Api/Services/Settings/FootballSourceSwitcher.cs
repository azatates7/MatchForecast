using System.Net;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Security;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.FootballSource;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Common;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Services.Settings;

/*
 * Futbol veri kaynağını çalışırken değiştirir (yönetim paneli => Veri kaynağı); yeniden başlatma gerekmez.
 * 1. Bzzoiro seçildiyse anahtar tek istekle denenir; geçersizse hiçbir şey değişmez.
 * 2. Seçim app_settings'e yazılır (yeniden başlatınca korunur) ve hemen geçerli olur.
 * 3. Eski kaynağın önbelleği silinir, yakın günlerin maçları okunup numaraları eşlenir. Eşleme API-Football hâlâ açıkken yapılırsa kayıtlı tahmin ve favoriler aynı maça bağlı kalır.
 */
public sealed class FootballSourceSwitcher(AppDbContext db, FootballSources sources, BzzoiroClient bzzoiro, FootballLinks links, IOddsProvider provider,
    IRedisCacheService cache, IServiceProvider services, IWebHostEnvironment environment, TimeProvider clock, ILogger<FootballSourceSwitcher> logger)
{
    private const string Prefix = "OddsProvider:";
    private const int DaysAhead = 7;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>
    /// Şu anki seçim ve durum.
    /// </summary>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Seçim, eşleme sayıları ve Bzzoiro kotası.</returns>
    public async Task<FootballSourceResponse> GetAsync(CancellationToken cancellationToken)
    {
        await links.LoadAsync(cancellationToken);
        var selection = sources.Selection;
        var quota = await bzzoiro.GetQuotaAsync() is { } q && q.UpdatedAt.UtcDateTime.Date == clock.GetUtcNow().UtcDateTime.Date ? q : null;

        return new FootballSourceResponse(selection.Matches.ToString(), selection.Players.ToString(), selection.Odds.ToString(), sources.HasBzzoiroKey,
            links.Count(FootballLinkKind.Fixture), links.Count(FootballLinkKind.Team), quota?.Limit, quota?.Remaining);
    }

    /// <summary>
    /// Kaynağı değiştirir.
    /// </summary>
    /// <param name="request">Yeni seçim ve isteğe bağlı yeni anahtar.</param>
    /// <param name="userName">Değiştiren kullanıcı.</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Yeni durum.</returns>
    public async Task<FootballSourceResponse> SwitchAsync(UpdateFootballSourceRequest request, string? userName, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            var selection = new FootballSourceSelection(FootballSources.Parse(request.Matches), FootballSources.Parse(request.Players), FootballSources.Parse(request.Odds));
            var newKey = string.IsNullOrWhiteSpace(request.BzzoiroKey) ? null : request.BzzoiroKey.Trim();
            var key = newKey ?? sources.BzzoiroKey;
            if (selection.UsesBzzoiro || newKey is not null)
                await TestKeyAsync(key, cancellationToken);

            await SaveAsync(selection, newKey, userName, cancellationToken);
            var changed = selection != sources.Selection;
            sources.Set(selection, key);
            if (changed)
            {
                logger.LogInformation("Football source changed by {User}: matches {Matches}, players {Players}, odds {Odds}.", userName, selection.Matches, selection.Players, selection.Odds);
                await RefreshAsync(cancellationToken);
            }

            return await GetAsync(cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task TestKeyAsync(string key, CancellationToken cancellationToken)
    {
        if (key.Length == 0)
            throw new ForecastException(Lang.T("Önce Bzzoiro API anahtarını girin.", "Enter the Bzzoiro API key first."), StatusCodes.Status400BadRequest);

        try
        {
            await bzzoiro.TestAsync(key, cancellationToken);
        }
        catch (BzzoiroException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new ForecastException(Lang.T("Bzzoiro bu anahtarı kabul etmedi; kaynak değiştirilmedi.", "Bzzoiro rejected this key; the source was not changed."),
                StatusCodes.Status400BadRequest);
        }
        catch (BzzoiroException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new ForecastException(Lang.T("Bzzoiro'nun günlük istek hakkı dolu; kaynak değiştirilmedi.", "The daily Bzzoiro quota is exhausted; the source was not changed."),
                StatusCodes.Status429TooManyRequests);
        }
        catch (BzzoiroException ex)
        {
            logger.LogWarning(ex, "Bzzoiro key test failed.");
            throw new ForecastException(Lang.T("Bzzoiro'ya ulaşılamadı; kaynak değiştirilmedi.", "Bzzoiro could not be reached; the source was not changed."));
        }
    }

    private async Task SaveAsync(FootballSourceSelection selection, string? newKey, string? userName, CancellationToken cancellationToken)
    {
        await SetAsync("Sources:Matches", selection.Matches.ToString(), false);
        await SetAsync("Sources:Players", selection.Players.ToString(), false);
        await SetAsync("Sources:Odds", selection.Odds.ToString(), false);
        if (newKey is not null)
            await SetAsync("Bzzoiro:ApiKey", services.GetRequiredService<IAppSettingsCrypto>().Encrypt(newKey), true);

        await db.SaveChangesAsync(cancellationToken);

        async Task SetAsync(string name, string value, bool encrypted)
        {
            var settingKey = Prefix + name;
            var setting = await db.AppSettings.FirstOrDefaultAsync(
                x => x.Environment == environment.EnvironmentName && x.TargetProject == DatabaseSettings.TargetProject && x.Key == settingKey, cancellationToken);
            if (setting is null)
                db.AppSettings.Add(setting = new AppSetting { Key = settingKey, TargetProject = DatabaseSettings.TargetProject, Environment = environment.EnvironmentName, CreatedAt = Now });

            setting.Value = value;
            setting.IsEncrypted = encrypted;
            setting.IsDeleted = false;
            setting.UpdatedAt = Now;
            setting.UpdatedBy = userName;
        }
    }

    private DateTime Now => clock.GetLocalNow().DateTime;

    // Seçim kaydedildikten sonra çalışır; buradaki hata değişikliği geri almaz, eşleme maçlar okundukça tamamlanır.
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            await cache.RemoveByPrefixAsync(CacheKeys.SourceDependent);
            var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
            for (var day = -1; day <= DaysAhead; day++)
                await provider.GetDayFixturesAsync(today.AddDays(day), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Matches could not be preloaded after the football source changed.");
        }
    }
}

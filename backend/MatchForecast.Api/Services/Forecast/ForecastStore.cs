using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Data.Configuration;
using MatchForecast.Common.Enums;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Persistence;

namespace MatchForecast.Api.Services.Forecast;

// Üretilen tahminleri veritabanında saklar (forecasts tablosu). Okuma tarafı hâlâ Redis'tir.
public sealed class ForecastStore(AppDbContext db, IOptions<AiOptions> aiOptions, TimeProvider? clock = null) : IForecastStore
{
    // Saat tek yerden (DI: TimeProvider.System); testlerde doğrudan oluşturulursa sistem saati.
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    // API yanıtıyla aynı biçim (camelCase, enum adları); frontend tipleriyle birebir okunabilir.
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public Task SaveAsync(ForecastResult result, CancellationToken cancellationToken) => SaveAsync(result, null, cancellationToken);

    /*
     * Tahmini (fixture başına tek satır, upsert) ve işlem kaydını (üretim başına bir satır) aynı SaveChanges'te yazar.
     * Maç başladıktan sonra üretilen tahmin, kayıtlı maç öncesi tahminin üzerine yazılmaz (ekran onu önbellekten gösterir): maç öncesi tahmin varsa isabet hesabı onu sayar.
     * Bu durumda yalnızca ikinci yarı analizi (varsa ve kayıtta yoksa) kayda eklenir. V2'de aynı kural: ForecastPersistence.java.
     * İşlem satırı UniqueId ile tekildir: Kafka aynı mesajı tekrar verirse ikinci satır eklenmez (idempotent).
     * Maç sonucu zaten biliniyorsa (geç üretilen tahmin) skor hemen yazılır; değilse sonuç toplayıcı doldurur.
     */
    public async Task SaveAsync(ForecastResult result, ForecastRequestInfo? request, CancellationToken cancellationToken)
    {
        var match = result.Match;
        var record = await db.Forecasts.FirstOrDefaultAsync(x => x.FixtureId == match.Id, cancellationToken);
        if (record is null)
        {
            record = new ForecastRecord { FixtureId = match.Id };
            db.Forecasts.Add(record);
        }
        else
        {
            record.UpdatedAt = _clock.GetLocalNow().DateTime;
        }

        if (record.ResultJson is { Length: > 0 } && record.GeneratedAt <= record.Kickoff && result.GeneratedAt > match.Kickoff)
        {
            AddSecondHalf(record, result);
        }
        else
        {
            // Entity'deki DateTime alanları İstanbul saatidir (AppDbContext UTC'ye çevirerek yazar).
            record.Kickoff = TimeZoneInfo.ConvertTime(match.Kickoff, Istanbul).DateTime;
            record.Country = match.Country;
            record.League = match.League;
            record.HomeTeam = match.HomeTeam;
            record.AwayTeam = match.AwayTeam;
            (record.AiProvider, record.AiModel) = aiOptions.Value.CurrentModel();
            record.ResultJson = JsonSerializer.Serialize(result, JsonOpts);
            record.GeneratedAt = TimeZoneInfo.ConvertTime(result.GeneratedAt, Istanbul).DateTime;
        }

        if (request is not null)
            await AddRequestAsync(request, match.Id, match.Kickoff, request.Kind, cancellationToken);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // Aynı scope'ta (ör. ön ısıtma döngüsü) sonraki kayıtlar bu başarısız değişikliği tekrar denemesin.
            db.ChangeTracker.Clear();
            throw;
        }
    }

    // Maç öncesi kayıt korunurken ikinci yarı analizi kaybolmasın; kayıtta zaten varsa değişmez.
    private static void AddSecondHalf(ForecastRecord record, ForecastResult result)
    {
        if (result.SecondHalf is null || JsonSerializer.Deserialize<ForecastResult>(record.ResultJson, JsonOpts) is not { SecondHalf: null } saved)
            return;

        record.ResultJson = JsonSerializer.Serialize(saved with { SecondHalf = result.SecondHalf }, JsonOpts);
    }

    public async Task<ForecastResult?> GetSavedAsync(int fixtureId, CancellationToken cancellationToken)
    {
        var json = await db.Forecasts.AsNoTracking().Where(x => x.FixtureId == fixtureId).Select(x => x.ResultJson).FirstOrDefaultAsync(cancellationToken);

        return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<ForecastResult>(TeamNames.Fix(json), JsonOpts);
    }

    public async Task SaveViewAsync(ForecastView view, ForecastRequestInfo request, CancellationToken cancellationToken)
    {
        if (!await AddRequestAsync(request, view.FixtureId, view.Kickoff, ForecastRequestKind.View, cancellationToken))
            return;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            db.ChangeTracker.Clear();
            throw;
        }
    }

    /*
     * İşlem satırını ekler (kaydetmez; çağıran SaveChanges yapar). UniqueId zaten varsa eklemez ve false döner: Kafka aynı mesajı tekrar verirse ikinci satır oluşmaz. Maç sonucu zaten biliniyorsa skor hemen yazılır; değilse sonuç toplayıcı doldurur.
     */
    private async Task<bool> AddRequestAsync(ForecastRequestInfo request, int fixtureId, DateTimeOffset kickoff, ForecastRequestKind kind, CancellationToken cancellationToken)
    {
        if (await db.ForecastRequests.AnyAsync(x => x.UniqueId == request.UniqueId, cancellationToken))
            return false;

        var settled = await db.MatchResults.AsNoTracking().FirstOrDefaultAsync(x => x.FixtureId == fixtureId, cancellationToken);
        db.ForecastRequests.Add(new ForecastRequest
        {
            UniqueId = request.UniqueId,
            Kind = kind,
            RequestedAt = TimeZoneInfo.ConvertTime(request.RequestedAt, Istanbul).DateTime,
            InitiatedBy = request.InitiatedBy.Length > 100 ? request.InitiatedBy[..100] : request.InitiatedBy,
            FixtureId = fixtureId,
            MatchStartDate = TimeZoneInfo.ConvertTime(kickoff, Istanbul).DateTime,
            MatchResultScore = settled is null ? null : ResultScore(settled)
        });

        return true;
    }

    // Biten maçta "ev-dep" (ör. "4-1"); iptal / erteleme gibi skorsuz sonuçta durum kodu (ör. "PST").
    public static string ResultScore(MatchResult result) =>
        result.HomeGoals is { } h && result.AwayGoals is { } a ? $"{h}-{a}" : result.Status;
}
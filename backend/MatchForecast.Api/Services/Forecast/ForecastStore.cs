using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MatchForecast.Common.Enums;
using MatchForecast.Infrastructure.Options;

namespace MatchForecast.Api.Services.Forecast;

// Üretilen tahminleri veritabanında saklar (forecasts tablosu). Okuma tarafı hâlâ Redis'tir.
/*
 * Tahmin üretiminin işlem bilgisi (forecast_requests satırı). Üretim anında ForecastService oluşturur; Kafka'da mesaj
 * başlıklarıyla taşınır (tahmin gövdesine girmez: önbelleğe ve kullanıcıya dönen cevaba başlatan bilgisi karışmasın).
 */
public sealed record ForecastRequestInfo(Guid UniqueId, string InitiatedBy, DateTimeOffset RequestedAt,
    ForecastRequestKind Kind = ForecastRequestKind.Generated)
{
    public static ForecastRequestInfo New(string? initiatedBy, ForecastRequestKind kind = ForecastRequestKind.Generated) =>
        new(Guid.CreateVersion7(), string.IsNullOrWhiteSpace(initiatedBy) ? ForecastInitiators.System : initiatedBy.Trim(), DateTimeOffset.Now, kind);
}

public interface IForecastStore
{
    // request null ise (eski mesaj, test) yalnızca tahmin kaydı güncellenir, işlem satırı yazılmaz.
    Task SaveAsync(ForecastResult result, ForecastRequestInfo? request, CancellationToken ct);

    // Hazır tahminin görüntülenmesi: yalnızca işlem satırı (Kind = View); tahmin kaydına dokunulmaz.
    Task SaveViewAsync(ForecastView view, ForecastRequestInfo request, CancellationToken ct);

    // Maç için kaydedilmiş son tahmin (forecasts.result_json); yoksa null. Önbellekten düşmüş bitmiş maçlar için.
    Task<ForecastResult?> GetSavedAsync(int fixtureId, CancellationToken ct);
}

/// <summary>Görüntüleme mesajının gövdesi: tahminin tamamı değil, işlem satırı için gereken maç bilgisi.</summary>
public sealed record ForecastView(int FixtureId, DateTimeOffset Kickoff);

public sealed class ForecastStore(AppDbContext db, IOptions<AiOptions> aiOptions) : IForecastStore
{
    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    // API yanıtıyla aynı biçim (camelCase, enum adları); frontend tipleriyle birebir okunabilir.
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public Task SaveAsync(ForecastResult result, CancellationToken ct) => SaveAsync(result, null, ct);

    /*
     * Tahmini (fixture başına tek satır, upsert) ve işlem kaydını (üretim başına bir satır) aynı SaveChanges'te yazar.
     * İşlem satırı UniqueId ile tekildir: Kafka aynı mesajı tekrar verirse ikinci satır eklenmez (idempotent).
     * Maç sonucu zaten biliniyorsa (geç üretilen tahmin) skor hemen yazılır; değilse sonuç toplayıcı doldurur.
     */
    public async Task SaveAsync(ForecastResult result, ForecastRequestInfo? request, CancellationToken ct)
    {
        var match = result.Match;
        var record = await db.Forecasts.FirstOrDefaultAsync(x => x.FixtureId == match.Id, ct);
        if (record is null)
        {
            record = new ForecastRecord { FixtureId = match.Id };
            db.Forecasts.Add(record);
        }
        else
        {
            record.UpdatedAt = DateTime.Now;
        }

        // Entity'deki DateTime alanları İstanbul saatidir (AppDbContext UTC'ye çevirerek yazar).
        record.Kickoff = TimeZoneInfo.ConvertTime(match.Kickoff, Istanbul).DateTime;
        record.Country = match.Country;
        record.League = match.League;
        record.HomeTeam = match.HomeTeam;
        record.AwayTeam = match.AwayTeam;
        (record.AiProvider, record.AiModel) = aiOptions.Value.CurrentModel();
        record.ResultJson = JsonSerializer.Serialize(result, JsonOpts);
        record.GeneratedAt = TimeZoneInfo.ConvertTime(result.GeneratedAt, Istanbul).DateTime;

        if (request is not null)
            await AddRequestAsync(request, match.Id, match.Kickoff, request.Kind, ct);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // Aynı scope'ta (ör. ön ısıtma döngüsü) sonraki kayıtlar bu başarısız değişikliği tekrar denemesin.
            db.ChangeTracker.Clear();
            throw;
        }
    }

    public async Task<ForecastResult?> GetSavedAsync(int fixtureId, CancellationToken ct)
    {
        var json = await db.Forecasts.AsNoTracking().Where(x => x.FixtureId == fixtureId).Select(x => x.ResultJson).FirstOrDefaultAsync(ct);
        return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<ForecastResult>(json, JsonOpts);
    }

    public async Task SaveViewAsync(ForecastView view, ForecastRequestInfo request, CancellationToken ct)
    {
        if (!await AddRequestAsync(request, view.FixtureId, view.Kickoff, ForecastRequestKind.View, ct))
            return;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            db.ChangeTracker.Clear();
            throw;
        }
    }

    /*
     * İşlem satırını ekler (kaydetmez; çağıran SaveChanges yapar). UniqueId zaten varsa eklemez ve false döner: Kafka aynı
     * mesajı tekrar verirse ikinci satır oluşmaz. Maç sonucu zaten biliniyorsa skor hemen yazılır; değilse sonuç toplayıcı doldurur.
     */
    private async Task<bool> AddRequestAsync(ForecastRequestInfo request, int fixtureId, DateTimeOffset kickoff, ForecastRequestKind kind, CancellationToken ct)
    {
        if (await db.ForecastRequests.AnyAsync(x => x.UniqueId == request.UniqueId, ct))
            return false;
        var settled = await db.MatchResults.AsNoTracking().FirstOrDefaultAsync(x => x.FixtureId == fixtureId, ct);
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
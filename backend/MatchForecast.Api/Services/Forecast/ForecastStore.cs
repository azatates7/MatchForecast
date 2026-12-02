using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Forecast;

// Üretilen tahminleri veritabanında saklar (forecasts tablosu). Okuma tarafı hâlâ Redis'tir.
/*
 * Tahmin üretiminin işlem bilgisi (forecast_requests satırı). Üretim anında ForecastService oluşturur; Kafka'da mesaj başlıklarıyla taşınır (tahmin gövdesine girmez: önbelleğe ve kullanıcıya dönen cevaba başlatan bilgisi karışmasın).
 */
public sealed record ForecastRequestInfo(Guid UniqueId, string InitiatedBy, DateTimeOffset RequestedAt)
{
    public static ForecastRequestInfo New(string? initiatedBy) =>
        new(Guid.CreateVersion7(), string.IsNullOrWhiteSpace(initiatedBy) ? ForecastInitiators.System : initiatedBy.Trim(), DateTimeOffset.Now);
}

public interface IForecastStore
{
    // request null ise (eski mesaj, test) yalnızca tahmin kaydı güncellenir, işlem satırı yazılmaz.
    Task SaveAsync(ForecastResult result, ForecastRequestInfo? request, CancellationToken ct);
}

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

        if (request is not null && !await db.ForecastRequests.AnyAsync(x => x.UniqueId == request.UniqueId, ct))
        {
            var settled = await db.MatchResults.AsNoTracking().FirstOrDefaultAsync(x => x.FixtureId == match.Id, ct);
            db.ForecastRequests.Add(new ForecastRequest
            {
                UniqueId = request.UniqueId,
                RequestedAt = TimeZoneInfo.ConvertTime(request.RequestedAt, Istanbul).DateTime,
                InitiatedBy = request.InitiatedBy.Length > 100 ? request.InitiatedBy[..100] : request.InitiatedBy,
                FixtureId = match.Id,
                MatchStartDate = record.Kickoff,
                MatchResultScore = settled is null ? null : ResultScore(settled)
            });
        }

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

    // Biten maçta "ev-dep" (ör. "4-1"); iptal / erteleme gibi skorsuz sonuçta durum kodu (ör. "PST").
    public static string ResultScore(MatchResult result) =>
        result.HomeGoals is { } h && result.AwayGoals is { } a ? $"{h}-{a}" : result.Status;
}
using MatchForecast.Common.Extensions;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Maç günü yardımcıları: gece analizinin hedef günü / penceresi (Lead, Target, RunWindow) ve gece yarısını geçen maçlar.
 *
 * Gece yarısını geçen maçlar: dün akşam başlayıp hâlâ süren maç (ör. 23:00'te başlayan Şampiyonlar Ligi maçı 00:00'dan sonra) bugünün listesinde de görünür; bitince (API-Football FT / AET / PEN) listeden kendiliğinden düşer.
 * - Maç listesi tarihe göre alınır (fixtures?date=), gece yarısından sonra "bugün" başka bir gündür; maç bu yüzden önbellek süresi dolduğu için değil, gün değiştiği için kayboluyordu. Önbellek süresi uzatılmaz: canlı skor 1 dk'da bir tazelenir.
 * - Yalnızca bugünün listesine ve gece CarryOverUntilHour'a kadar (İstanbul) eklenir; bu pencerenin dışında dünün listesi hiç sorulmaz (ek API-Football isteği yok). Pencerede dünün listesi kendi önbelleğinden okunur (canlıyken 1 dk).
 * - Aday: dünün listesinde olan (liste zaten bitmiş maçları ve "NS"de takılı kalanları içermez) ve başlama saati geçmiş maç.
 * - Dünün listesi alınamazsa (kota vb.) bugünün listesi değişmeden döner.
 * Misafir kuralı değişmez (yalnızca bugünün Süper Lig maçları, GuestAccess).
 */
public static class MatchDay
{
    /*
     * Gece analizi için maç günü bir saat önce başlar: 23:00'ten sonraki çalışma (varsayılan 23:45) ERTESİ günün maçlarını hazırlar (DailyForecastJob), eksik oyuncu araması o maçlar için maç günü araması yapar (GeminiAbsenceResearcher) ve "günün popüler maçları" penceresi buna göre kayar (JobRunStore.LatestPickedAsync).
     */
    public static readonly TimeSpan Lead = TimeSpan.FromHours(1);

    // Gece analizinin hedef günü: 23:00 ve sonrası ertesi gün, öncesi bugün (İstanbul saati).
    public static DateOnly Target(DateTimeOffset? now = null) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now ?? TimeProvider.System.GetUtcNow(), IstanbulTime.Zone).Add(Lead).DateTime);

    // day gününün seçimini yapan gece analizi çalışmalarının başlama aralığı (İstanbul yerel saati, job_run_details.started_at): önceki gün 23:00 (dahil) – o gün 23:00 (hariç).
    public static (DateTime From, DateTime To) RunWindow(DateOnly day)
    {
        var start = day.ToDateTime(TimeOnly.MinValue) - Lead;

        return (start, start.AddDays(1));
    }

    // ---- Gece yarısını geçen maçlar (aşağıdaki açıklama) ----

    public const int CarryOverUntilHour = 6;

    public static bool IsCarryOverWindow(DateOnly day, DateTimeOffset nowIstanbul) =>
        day == DateOnly.FromDateTime(nowIstanbul.DateTime) && nowIstanbul.Hour < CarryOverUntilHour;

    public static bool IsCarriedOver(MatchSummary match, DateTimeOffset now) =>
        !MatchStatus.IsFinished(match.Status)
        && match.Kickoff <= now
        && !MatchStatus.IsStaleNotStarted(match.Status, match.Kickoff, now);

    // Dünden devam eden maçlar (pencere dışında ya da hata olursa boş).
    public static async Task<IReadOnlyList<MatchSummary>> CarriedOverAsync(IOddsProvider odds, DateOnly day, CancellationToken cancellationToken,
        DateTimeOffset? now = null)
    {
        var at = now ?? IstanbulTime.Now;
        if (!IsCarryOverWindow(day, at))
            return [];

        try
        {
            return (await odds.GetMatchesAsync(day.AddDays(-1), cancellationToken)).Where(m => IsCarriedOver(m, at)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [];
        }
    }

    // Günün listesi + dünden devam eden maçlar (önce, başlama saatine göre sıralı).
    public static async Task<IReadOnlyList<MatchSummary>> WithCarryOverAsync(IOddsProvider odds, DateOnly day, CancellationToken cancellationToken,
        DateTimeOffset? now = null)
    {
        var list = await odds.GetMatchesAsync(day, cancellationToken);
        var carried = await CarriedOverAsync(odds, day, cancellationToken, now);
        if (carried.Count == 0)
            return list;

        var ids = list.Select(m => m.Id).ToHashSet();

        return [.. carried.Where(m => !ids.Contains(m.Id)), .. list];
    }
}
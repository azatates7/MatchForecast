using MatchForecast.Common;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Gece yarısını geçen maçlar: dün akşam başlayıp hâlâ süren maç (ör. 23:00'te başlayan Şampiyonlar Ligi maçı 00:00'dan
 * sonra) bugünün listesinde de görünür; bitince (API-Football FT / AET / PEN) listeden kendiliğinden düşer.
 * - Maç listesi tarihe göre alınır (fixtures?date=), gece yarısından sonra "bugün" başka bir gündür; maç bu yüzden önbellek
 *   süresi dolduğu için değil, gün değiştiği için kayboluyordu. Önbellek süresi uzatılmaz: canlı skor 1 dk'da bir tazelenir.
 * - Yalnızca bugünün listesine ve gece CarryOverUntilHour'a kadar (İstanbul) eklenir; bu pencerenin dışında dünün listesi
 *   hiç sorulmaz (ek API-Football isteği yok). Pencerede dünün listesi kendi önbelleğinden okunur (canlıyken 1 dk).
 * - Aday: dünün listesinde olan (liste zaten bitmiş maçları ve "NS"de takılı kalanları içermez) ve başlama saati geçmiş maç.
 * - Dünün listesi alınamazsa (kota vb.) bugünün listesi değişmeden döner.
 * Misafir kuralı değişmez (yalnızca bugünün Süper Lig maçları, GuestAccess).
 */
public static class MatchDay
{
    public const int CarryOverUntilHour = 6;

    public static bool IsCarryOverWindow(DateOnly day, DateTimeOffset nowIstanbul) =>
        day == DateOnly.FromDateTime(nowIstanbul.DateTime) && nowIstanbul.Hour < CarryOverUntilHour;

    public static bool IsCarriedOver(MatchSummary match, DateTimeOffset now) =>
        !MatchStatus.IsFinished(match.Status)
        && match.Kickoff <= now
        && !MatchStatus.IsStaleNotStarted(match.Status, match.Kickoff, now);

    // Dünden devam eden maçlar (pencere dışında ya da hata olursa boş).
    public static async Task<IReadOnlyList<MatchSummary>> CarriedOverAsync(IOddsProvider odds, DateOnly day, CancellationToken ct,
        DateTimeOffset? now = null)
    {
        var at = now ?? IstanbulTime.Now;
        if (!IsCarryOverWindow(day, at))
            return [];
        try
        {
            return (await odds.GetMatchesAsync(day.AddDays(-1), ct)).Where(m => IsCarriedOver(m, at)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [];
        }
    }

    // Günün listesi + dünden devam eden maçlar (önce, başlama saatine göre sıralı).
    public static async Task<IReadOnlyList<MatchSummary>> WithCarryOverAsync(IOddsProvider odds, DateOnly day, CancellationToken ct,
        DateTimeOffset? now = null)
    {
        var list = await odds.GetMatchesAsync(day, ct);
        var carried = await CarriedOverAsync(odds, day, ct, now);
        if (carried.Count == 0)
            return list;
        var ids = list.Select(m => m.Id).ToHashSet();
        return [.. carried.Where(m => !ids.Contains(m.Id)), .. list];
    }
}
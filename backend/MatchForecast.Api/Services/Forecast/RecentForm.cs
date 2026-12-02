using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Form (son 5 resmi maç) API-Football'un oynanmış maçlarından, gösterilen maçın başlama saatine göre hesaplanır:
 * - Last5: başlama saatine kadar (dahil) oynanmış son 5 maç, en yeni önce. Bitmiş maç açılınca maçın kendi sonucu da
 *   girer; ileri tarihli maçta öncesindeki 5 maç. Sonradan oynanan maçlar sayılmaz.
 * - LastMatchDate / LastMatchCompetition: bu maçtan ÖNCEKİ son maç (dinlenme süresi için).
 * Gemini'nin bulduğu diğer alanlar (sıra, iç saha / deplasman ortalamaları, xG, PPDA) korunur. API verisi yoksa
 * (istek başarısız, takım numarası bilinmiyor) mevcut form olduğu gibi kalır.
 */
public static class RecentForm
{
    // Saat farkı / yuvarlama payı: başlama saati aynı maç "bu maç" sayılır.
    private static readonly TimeSpan SameMatch = TimeSpan.FromMinutes(30);

    public static TeamForm? Apply(TeamForm? current, string team, IReadOnlyList<TeamRecentMatch> recent, DateTimeOffset kickoff)
    {
        var upToMatch = recent.Where(m => m.Kickoff <= kickoff + SameMatch).OrderByDescending(m => m.Kickoff).ToList();
        if (upToMatch.Count == 0)
            return current;

        var last5 = string.Concat(upToMatch.Take(5).Select(m => m.Result));
        var previous = upToMatch.FirstOrDefault(m => m.Kickoff < kickoff - SameMatch);
        var lastDate = previous is null ? current?.LastMatchDate : DateOnly.FromDateTime(previous.Kickoff.ToLocalTime().DateTime);
        var lastCompetition = previous is null ? current?.LastMatchCompetition : previous.Competition;

        return current is null
            ? new TeamForm(team, last5, null, null, null, null, null, null, lastDate, lastCompetition)
            : current with { Last5 = last5, LastMatchDate = lastDate, LastMatchCompetition = lastCompetition };
    }
}
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Form (son 5 resmi maç) API-Football'un oynanmış maçlarından, gösterilen maçın başlama saatine göre hesaplanır:
 * - Last5: başlama saatine kadar (dahil) oynanmış son 5 maç, en yeni önce. Bitmiş maç açılınca maçın kendi sonucu da
 *   girer; ileri tarihli maçta öncesindeki 5 maç. Sonradan oynanan maçlar sayılmaz.
 * - LastMatchDate / LastMatchCompetition: bu maçtan ÖNCEKİ son maç (dinlenme süresi için).
 * Diğer alanlar (sıra, iç saha / deplasman ortalamaları: StandingsForm) korunur. API verisi yoksa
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
            ? new TeamForm(team, last5, null, null, null, null, lastDate, lastCompetition)
            : current with { Last5 = last5, LastMatchDate = lastDate, LastMatchCompetition = lastCompetition };
    }

    /// <summary>
    /// Yöneticiye gösterilen maç öncesi son maçlar: bu maçtan önce oynananlar, en yeni önce.
    /// Bitmiş maç açılsa da maçın kendisi listeye girmez (maç öncesi tablo).
    /// </summary>
    /// <param name="team">Takımın fikstürdeki adı.</param>
    /// <param name="recent">Takımın oynanmış maçları (API-Football).</param>
    /// <param name="kickoff">Bu maçın başlama zamanı.</param>
    /// <returns>Bu maçtan önceki son 5 maç.</returns>
    public static TeamRecentForm Before(string team, IReadOnlyList<TeamRecentMatch> recent, DateTimeOffset kickoff) =>
        new(team, recent.Where(m => m.Kickoff < kickoff - SameMatch).OrderByDescending(m => m.Kickoff).Take(5).ToList());
}
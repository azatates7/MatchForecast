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

        var recent5 = upToMatch.Take(5).ToList();
        var last5 = string.Concat(recent5.Select(m => m.Result));
        // Rakip / skor yalnızca yeni önbellek kayıtlarında var; biri eksikse prompt harf dizisini yazar.
        IReadOnlyList<TeamRecentMatch>? details = recent5.All(m => m.Opponent is not null && m.GoalsFor is not null) ? recent5 : null;
        var previous = upToMatch.FirstOrDefault(m => m.Kickoff < kickoff - SameMatch);
        var lastDate = previous is null ? current?.LastMatchDate : DateOnly.FromDateTime(previous.Kickoff.ToLocalTime().DateTime);
        var lastCompetition = previous is null ? current?.LastMatchCompetition : previous.Competition;

        return current is null
            ? new TeamForm(team, last5, null, null, null, null, lastDate, lastCompetition, Recent: details)
            : current with { Last5 = last5, LastMatchDate = lastDate, LastMatchCompetition = lastCompetition, Recent = details };
    }

    // İki ayaklı eşleşmede ilk maç en fazla bu kadar önce oynanmış sayılır (eleme turları genelde 1-3 hafta arayla).
    private static readonly TimeSpan FirstLegWindow = TimeSpan.FromDays(60);

    /// <summary>
    /// Eleme turunda iki takımın aynı turnuvadaki önceki karşılaşmasını (iki ayaklı eşleşmenin ilk maçı) bulur.
    /// Lig / grup / lig aşaması maçlarında ya da tur bilinmiyorsa aranmaz.
    /// </summary>
    /// <param name="match">Bu maç (tur ve rakip için).</param>
    /// <param name="homeRecent">Ev sahibinin oynanmış maçları (API-Football).</param>
    /// <returns>Ev sahibinin gözünden ilk maç; bulunamazsa null.</returns>
    public static TeamRecentMatch? FirstLeg(MatchSummary match, IReadOnlyList<TeamRecentMatch> homeRecent)
    {
        if (!IsKnockout(match.Round))
            return null;
        return homeRecent
            .Where(m => m.Kickoff < match.Kickoff - SameMatch && m.Kickoff > match.Kickoff - FirstLegWindow
                        && string.Equals(m.Opponent, match.AwayTeam, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(m.Competition, match.League, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.Kickoff)
            .FirstOrDefault();
    }

    /// <summary>
    /// Tur adı eleme turu mu ("Round of 16", "Quarter-finals", "Play-offs"…) ?
    /// Lig ("Regular Season"), grup ve lig aşaması ("League Stage") eleme sayılmaz.
    /// </summary>
    /// <param name="round">API-Football league.round.</param>
    /// <returns>Eleme turuysa true; tur bilinmiyorsa false.</returns>
    public static bool IsKnockout(string? round) =>
        round is { Length: > 0 } r
        && !r.Contains("Regular Season", StringComparison.OrdinalIgnoreCase)
        && !r.Contains("League Stage", StringComparison.OrdinalIgnoreCase)
        && !r.Contains("Group", StringComparison.OrdinalIgnoreCase);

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
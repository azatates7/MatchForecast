using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Resmi 11'deki teknik direktörler (API-Football fixtures/lineups, takım başına "coach"). Maça özeldir: hoca değişikliğini coachs ucundaki kariyer listesinden önce ve doğru yansıtır. Takım adıyla eşlenir; ad tutmazsa API'nin sırası (önce ev sahibi) kullanılır.
 */
public static class CoachLineups
{
    public static MatchCoaches FromLineups(MatchSummary match, IReadOnlyList<TeamLineup>? lineups)
    {
        if (lineups is not { Count: > 0 })
            return new MatchCoaches(null, null);

        var home = Find(lineups, match.HomeTeam) ?? (lineups.Count == 2 ? lineups[0] : null);
        var away = Find(lineups, match.AwayTeam) ?? (lineups.Count == 2 ? lineups[1] : null);

        return new MatchCoaches(Clean(home?.Coach), Clean(away?.Coach));
    }

    // Başka bir maçın (takımın son maçı) kadrosunda bu takımın teknik direktörü; yalnızca ad eşleşirse (sıraya güvenilmez).
    public static string? ForTeam(IReadOnlyList<TeamLineup>? lineups, string team) =>
        lineups is { Count: > 0 } ? Clean(Find(lineups, team)?.Coach) : null;

    /*
     * Resmi 11'deki ad kısaltmaysa ("A. Schreuder") kayıttaki tam ad yalnızca aynı soyadla bitiyorsa kullanılır (kayıt eski hocayı gösteriyorsa kısaltma kalır). Resmi 11'de ad yoksa kayıttaki ad.
     */
    public static string? Prefer(string? lineupCoach, string? registered)
    {
        if (lineupCoach is null)
            return registered;

        var surname = lineupCoach[(lineupCoach.LastIndexOf(' ') + 1)..];

        return registered is not null && registered.EndsWith(" " + surname, StringComparison.OrdinalIgnoreCase)
            ? registered
            : lineupCoach;
    }

    /// <summary>
    /// İki ad aynı kişi mi: soyad (son kelime) büyük/küçük harf duyarsız karşılaştırılır ("G. van Bronckhorst" ile "Giovanni van Bronckhorst" aynı).
    /// </summary>
    /// <param name="a">Ad (kısaltma olabilir)</param>
    /// <param name="b">Ad (kısaltma olabilir)</param>
    /// <returns>Soyadlar aynıysa true</returns>
    public static bool SamePerson(string a, string b) => string.Equals(Surname(a), Surname(b), StringComparison.OrdinalIgnoreCase);

    private static string Surname(string name)
    {
        var trimmed = name.Trim();

        return trimmed[(trimmed.LastIndexOf(' ') + 1)..];
    }

    private static TeamLineup? Find(IReadOnlyList<TeamLineup> lineups, string team) =>
        lineups.FirstOrDefault(l => string.Equals(l.Team, team, StringComparison.OrdinalIgnoreCase));

    private static string? Clean(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();
}
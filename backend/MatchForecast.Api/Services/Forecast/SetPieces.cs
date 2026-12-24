using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Takımın duran top verisi: son 5 maçta kullandığı ve verdiği korner (xG ile aynı istatistik cevabından, ek istek yok) ve bu sezonki penaltı golleri.
 * API-Football duran toptan atılan golü ayrı vermez. Yalnızca bilgidir: korneri çok takımlar 2025 sezonunda beklenen kadar, 2026'da beklenenden çok gol attı; sonuç tutarlı olmadığı için sayıya katılmaz.
 */
public static class SetPieces
{
    private const int MinMatches = 3;
    private const double HighCorners = 6;
    private const double LowCorners = 4;

    /// <summary>
    /// Takımın duran top satırı.
    /// </summary>
    /// <param name="side">Takım.</param>
    /// <param name="before">Bu andan önce oynanmış maçlar sayılır.</param>
    /// <param name="load">Maç numarasından iki takımın istatistiğini getirir (alınamazsa null).</param>
    /// <returns>Satır; ne korner ne oyuncu verisi varsa null.</returns>
    public static async Task<SetPieceStrength?> OfAsync(InsightSide side, DateTimeOffset before, Func<int, Task<MatchXg?>> load)
    {
        int own = 0, other = 0, count = 0;
        foreach (var m in side.Recent.Where(r => r.FixtureId > 0 && r.Kickoff < before).OrderByDescending(r => r.Kickoff).Take(RecentXg.Window))
        {
            if (await load(m.FixtureId) is not { HomeCorners: { } home, AwayCorners: { } away } stats || (stats.HomeTeamId != side.TeamId && stats.AwayTeamId != side.TeamId))
                continue;

            own += stats.HomeTeamId == side.TeamId ? home : away;
            other += stats.HomeTeamId == side.TeamId ? away : home;
            count++;
        }

        var penalties = side.Players.Sum(p => p.PenaltiesScored);
        if (count < MinMatches)
            return side.Players.Count == 0 ? null : new SetPieceStrength(side.Team, null, null, 0, penalties, null);

        var average = Math.Round(own / (double)count, 1);

        return new SetPieceStrength(side.Team, average, Math.Round(other / (double)count, 1), count, penalties,
            average >= HighCorners ? InsightLevels.High : average < LowCorners ? InsightLevels.Low : InsightLevels.Medium);
    }
}

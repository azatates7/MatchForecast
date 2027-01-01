using MatchForecast.Api.Services.Absences;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Takımın duran top verisi: son 5 maçta kullandığı ve verdiği korner (xG ile aynı istatistik cevabından, ek istek yok) bu sezonki penaltıları ve Türkiye'de lig gollerinin türü (GoalTypePages).
 * API-Football duran toptan ve kafayla atılan golü ayrı vermez; TFF kafa golünü yazar, korner ve serbest vuruş golünü yazmaz. Yalnızca bilgidir: korneri çok takımlar 2025 sezonunda beklenen kadar, 2026'da beklenenden çok gol attı; sonuç tutarlı olmadığı için sayıya katılmaz.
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
    /// <param name="goals">Lig gollerinin türü; bilinmiyorsa null.</param>
    /// <param name="researched">Aramada bulunan penaltılar; oyuncu istatistiğinde yoksa kullanılır.</param>
    /// <returns>Satır; korner, penaltı ve gol türü bilinmiyorsa null.</returns>
    public static async Task<SetPieceStrength?> OfAsync(InsightSide side, DateTimeOffset before, Func<int, Task<MatchXg?>> load, GoalTypes? goals = null,
        TeamPenalties? researched = null)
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

        // Atılan bilinmiyorsa kaçan tek başına yazılmaz: takım hiç penaltı atmamış gibi görünür.
        var known = PenaltyResearch.IsKnown(side.Players);
        var penalties = known ? side.Players.Sum(p => p.PenaltiesScored ?? 0) : researched?.Scored;
        var missed = known ? side.Players.Sum(p => p.PenaltiesMissed) : researched?.Missed;
        if (count < MinMatches)
            return penalties is null && goals is null ? null : new SetPieceStrength(side.Team, null, null, 0, penalties, null, missed, goals);

        var average = Math.Round(own / (double)count, 1);

        return new SetPieceStrength(side.Team, average, Math.Round(other / (double)count, 1), count, penalties,
            average >= HighCorners ? InsightLevels.High : average < LowCorners ? InsightLevels.Low : InsightLevels.Medium, missed, goals);
    }
}

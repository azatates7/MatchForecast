using MatchForecast.Api.Options;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Veriye dayalı gol beklentisi: puan durumundaki iç saha / deplasman gol ortalamalarından (API-Football standings "home" / "away"), modelden bağımsız.
 * - Lig ortalaması: tüm takımların iç saha maçlarında atılan gol / iç saha maçı (LH) ve deplasman maçlarında atılan gol / deplasman maçı (LA).
 * - Ev λ = LH × (ev sahibinin iç sahada attığı gol oranı / LH) × (deplasman takımının deplasmanda yediği gol oranı / LH); deplasman λ aynı şekilde LA ile.
 * - Az maçlı takımın oranı lig ortalamasına (1) doğru çekilir: ağırlık = maç / (maç + GoalBaselineShrinkMatches). Sezon başında 2 maçla 3 gol atan takım "1,5 gol" sayılmaz.
 * - Puan durumu yoksa (kupa, eleme) ya da ligde yeterli iç saha maçı yoksa (GoalBaselineMinLeagueMatches) null: model tek başına çalışır.
 * Model bu değeri prompt'ta görür (ForecastPrompt) ve en fazla GoalBaselineMaxDeviation sapabilir (Anchor): eksik oyuncu, ilk 11, hoca değişikliği gibi bu verinin bilmediği nedenler için pay kalır, ama aynı maça iki çağrıda çok farklı gol beklentisi gelmez.
 */
public sealed record GoalBaseline(double Home, double Away, double LeagueHome, double LeagueAway, int LeagueMatches)
{
    /// <summary>
    /// Puan durumundan gol beklentisini hesaplar.
    /// </summary>
    /// <param name="standings">Maçın liginin puan durumu</param>
    /// <param name="match">Maç</param>
    /// <param name="opt">Tahmin ayarları</param>
    /// <returns>Beklenti; hesaplanamazsa null</returns>
    public static GoalBaseline? From(LeagueStandings? standings, MatchSummary match, ForecastOptions opt)
    {
        if (standings is null || standings.Rows.Count == 0)
            return null;

        var homeRow = Find(standings, match.HomeTeamId, match.HomeTeam);
        var awayRow = Find(standings, match.AwayTeamId, match.AwayTeam);
        if (homeRow?.Home is not { } home || awayRow?.Away is not { } away)
            return null;

        var homeRecords = standings.Rows.Select(r => r.Home).OfType<VenueRecord>().ToList();
        var awayRecords = standings.Rows.Select(r => r.Away).OfType<VenueRecord>().ToList();
        var leagueMatches = homeRecords.Sum(r => r.Played);
        var awayMatches = awayRecords.Sum(r => r.Played);
        if (leagueMatches < Math.Max(1, opt.GoalBaselineMinLeagueMatches) || awayMatches == 0)
            return null;

        var leagueHome = homeRecords.Sum(r => r.GoalsFor) / (double)leagueMatches;
        var leagueAway = awayRecords.Sum(r => r.GoalsFor) / (double)awayMatches;
        if (leagueHome <= 0 || leagueAway <= 0)
            return null;

        var k = Math.Max(0, opt.GoalBaselineShrinkMatches);
        double Ratio(int goals, int played, double average) =>
            played == 0 ? 1 : 1 + (goals / (double)played / average - 1) * played / (played + k);

        var homeLambda = leagueHome * Ratio(home.GoalsFor, home.Played, leagueHome) * Ratio(away.GoalsAgainst, away.Played, leagueHome);
        var awayLambda = leagueAway * Ratio(away.GoalsFor, away.Played, leagueAway) * Ratio(home.GoalsAgainst, home.Played, leagueAway);

        return new GoalBaseline(Math.Round(homeLambda, 2), Math.Round(awayLambda, 2), Math.Round(leagueHome, 2), Math.Round(leagueAway, 2), leagueMatches);
    }

    /// <summary>
    /// Modelin ev / deplasman gol beklentisini bu değerin ±maxDeviation aralığına çeker.
    /// İlk yarı beklentisi aynı oranda ölçeklenir; model değer vermediyse bu değer kullanılır.
    /// </summary>
    /// <param name="ai">Modelin cevabı</param>
    /// <param name="maxDeviation">En fazla sapma oranı (0,2 = %20)</param>
    /// <returns>Düzeltilmiş cevap</returns>
    public AiStatsResponse Anchor(AiStatsResponse ai, double maxDeviation)
    {
        var d = Math.Clamp(maxDeviation, 0, 1);
        double Clamp(double? value, double baseline) => Math.Round(Math.Clamp(value ?? baseline, baseline * (1 - d), baseline * (1 + d)), 2);

        var home = Clamp(ai.HomeGoals?.Expected, Home);
        var away = Clamp(ai.AwayGoals?.Expected, Away);
        var reason = LocalizedText.Of("Puan durumundaki iç saha / deplasman gol ortalamalarından.", "From home / away goal averages in the standings.");
        AiMetric Metric(AiMetric? original, double value) =>
            original is null ? new AiMetric(value, reason.Tr, reason.En) : original with { Expected = value };

        var firstHalf = ai.FirstHalfGoals;
        if (firstHalf?.Expected is { } fh && ai.HomeGoals?.Expected is { } aiHome && ai.AwayGoals?.Expected is { } aiAway && aiHome + aiAway > 0)
            firstHalf = firstHalf with { Expected = Math.Round(fh * (home + away) / (aiHome + aiAway), 2) };

        return ai with { HomeGoals = Metric(ai.HomeGoals, home), AwayGoals = Metric(ai.AwayGoals, away), FirstHalfGoals = firstHalf };
    }

    private static StandingRow? Find(LeagueStandings standings, int? teamId, string team) =>
        standings.Rows.FirstOrDefault(r => teamId is not null && r.TeamId == teamId)
        ?? standings.Rows.FirstOrDefault(r => string.Equals(r.Team, team, StringComparison.OrdinalIgnoreCase));
}
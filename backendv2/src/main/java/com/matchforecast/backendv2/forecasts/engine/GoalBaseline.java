package com.matchforecast.backendv2.forecasts.engine;

import java.util.List;
import java.util.Objects;

import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiMetric;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiStatsResponse;
import com.matchforecast.backendv2.matches.MatchData.LeagueStandings;
import com.matchforecast.backendv2.matches.MatchData.StandingRow;
import com.matchforecast.backendv2.matches.MatchData.VenueRecord;
import com.matchforecast.backendv2.matches.MatchSummary;

/**
 * Veriye dayalı gol beklentisi: puan durumundaki iç saha / deplasman gol ortalamalarından, modelden bağımsız; v1'deki GoalBaseline ile aynı formül.
 * - Lig ortalaması: iç saha maçlarında atılan gol / iç saha maçı (LH) ve deplasman maçlarında atılan gol / deplasman maçı (LA).
 * - Ev λ = LH × (ev sahibinin iç sahada attığı gol oranı / LH) × (deplasman takımının deplasmanda yediği gol oranı / LH); deplasman λ aynı şekilde LA ile.
 * - Az maçlı takımın oranı lig ortalamasına (1) doğru çekilir: ağırlık = maç / (maç + goalBaselineShrinkMatches).
 * - Puan durumu yoksa (kupa, eleme) ya da ligde yeterli iç saha maçı yoksa null: model tek başına çalışır.
 * Model bu değeri istemde görür ve en fazla goalBaselineMaxDeviation sapabilir (anchor).
 *
 * @param home Ev sahibi gol beklentisi
 * @param away Deplasman gol beklentisi
 * @param leagueHome Ligde iç saha maçı başına ev sahibi golü
 * @param leagueAway Ligde deplasman maçı başına deplasman golü
 * @param leagueMatches Ortalamaların dayandığı maç sayısı
 */
public record GoalBaseline(double home, double away, double leagueHome, double leagueAway, int leagueMatches) {

    private static final String REASON = "Puan durumundaki iç saha / deplasman gol ortalamalarından.";
    private static final String REASON_EN = "From home / away goal averages in the standings.";

    /**
     * Puan durumundan gol beklentisini hesaplar.
     *
     * @param standings Maçın liginin puan durumu; null olabilir
     * @param match Maç
     * @param options Tahmin ayarları
     * @return Beklenti; hesaplanamazsa null
     */
    public static GoalBaseline from(LeagueStandings standings, MatchSummary match, ForecastProperties options) {
        if (standings == null || standings.rows().isEmpty()) {
            return null;
        }

        StandingRow homeRow = find(standings, match.homeTeamId(), match.homeTeam());
        StandingRow awayRow = find(standings, match.awayTeamId(), match.awayTeam());
        if (homeRow == null || homeRow.home() == null || awayRow == null || awayRow.away() == null) {
            return null;
        }

        List<VenueRecord> homeRecords = standings.rows().stream().map(StandingRow::home).filter(Objects::nonNull).toList();
        List<VenueRecord> awayRecords = standings.rows().stream().map(StandingRow::away).filter(Objects::nonNull).toList();
        int leagueMatches = homeRecords.stream().mapToInt(VenueRecord::played).sum();
        int awayMatches = awayRecords.stream().mapToInt(VenueRecord::played).sum();
        if (leagueMatches < Math.max(1, options.goalBaselineMinLeagueMatches()) || awayMatches == 0) {
            return null;
        }

        double leagueHome = homeRecords.stream().mapToInt(VenueRecord::goalsFor).sum() / (double) leagueMatches;
        double leagueAway = awayRecords.stream().mapToInt(VenueRecord::goalsFor).sum() / (double) awayMatches;
        if (leagueHome <= 0 || leagueAway <= 0) {
            return null;
        }

        VenueRecord home = homeRow.home();
        VenueRecord away = awayRow.away();
        double shrink = Math.max(0, options.goalBaselineShrinkMatches());
        double homeExpected = leagueHome * ratio(home.goalsFor(), home.played(), leagueHome, shrink)
            * ratio(away.goalsAgainst(), away.played(), leagueHome, shrink);
        double awayExpected = leagueAway * ratio(away.goalsFor(), away.played(), leagueAway, shrink)
            * ratio(home.goalsAgainst(), home.played(), leagueAway, shrink);

        return new GoalBaseline(PoissonMath.round(homeExpected, 2), PoissonMath.round(awayExpected, 2), PoissonMath.round(leagueHome, 2),
            PoissonMath.round(leagueAway, 2), leagueMatches);
    }

    /**
     * Modelin ev / deplasman gol beklentisini bu değerin ±maxDeviation aralığına çeker.
     * İlk yarı beklentisi aynı oranda ölçeklenir; model değer vermediyse bu değer kullanılır.
     *
     * @param response Modelin cevabı
     * @param maxDeviation En fazla sapma oranı (0,2 = %20)
     * @return Düzeltilmiş cevap
     */
    public AiStatsResponse anchor(AiStatsResponse response, double maxDeviation) {
        double deviation = Math.max(0, Math.min(1, maxDeviation));
        Double aiHome = expected(response.homeGoals());
        Double aiAway = expected(response.awayGoals());
        double anchoredHome = clamp(aiHome, home, deviation);
        double anchoredAway = clamp(aiAway, away, deviation);

        AiMetric firstHalf = response.firstHalfGoals();
        Double aiFirstHalf = expected(firstHalf);
        if (aiFirstHalf != null && aiHome != null && aiAway != null && aiHome + aiAway > 0) {
            double scaled = PoissonMath.round(aiFirstHalf * (anchoredHome + anchoredAway) / (aiHome + aiAway), 2);
            firstHalf = new AiMetric(scaled, firstHalf.reasoning(), firstHalf.reasoningEn());
        }

        return new AiStatsResponse(response.summary(), response.summaryEn(), metric(response.homeGoals(), anchoredHome),
            metric(response.awayGoals(), anchoredAway), firstHalf, response.corners(), response.yellowCards(), response.redCards(),
            response.penalties());
    }

    private static Double expected(AiMetric metric) {
        return metric == null ? null : metric.expected();
    }

    private static double clamp(Double value, double baseline, double deviation) {
        double start = value == null ? baseline : value;

        return PoissonMath.round(Math.max(baseline * (1 - deviation), Math.min(baseline * (1 + deviation), start)), 2);
    }

    private static AiMetric metric(AiMetric original, double value) {
        return original == null ? new AiMetric(value, REASON, REASON_EN) : new AiMetric(value, original.reasoning(), original.reasoningEn());
    }

    // Takımın gol oranının lig ortalamasına oranı; az maçta 1'e (ortalama takım) yaklaşır.
    private static double ratio(int goals, int played, double average, double shrink) {
        return played == 0 ? 1 : 1 + (goals / (double) played / average - 1) * played / (played + shrink);
    }

    private static StandingRow find(LeagueStandings standings, Integer teamId, String team) {
        return standings.rows().stream()
            .filter(row -> teamId != null && teamId.equals(row.teamId()))
            .findFirst()
            .or(() -> standings.rows().stream().filter(row -> row.team() != null && row.team().equalsIgnoreCase(team)).findFirst())
            .orElse(null);
    }
}

package com.matchforecast.backendv2.forecasts.engine;

import java.util.List;
import java.util.Objects;
import java.util.stream.Stream;

import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiMetric;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiStatsResponse;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.StandingRow;
import com.matchforecast.backendv2.models.common.match.VenueRecord;

/**
 * Veriye dayalı beklenti, modelden bağımsız; v1'deki GoalBaseline ile aynı formül. Kaynaklar, sırayla:
 * 1. SeasonRatings.forLeague: ligin bu ve önceki sezon maçları (son maçlar ağır, xG ve Elo dahil); korner, sarı kart ve ilk yarı golünü de verir.
 * 2. SeasonRatings.forCup: kupa ve Avrupa maçında takımların Elo'su ve lig farkı. Takımlar aynı üst ligdeyse ve ligin xG'si varsa 1. kaynak kullanılır (SeasonRatingsLoader).
 * 3. From: puan durumundaki iç saha / deplasman gol ortalamaları; ilk ikisi alınamazsa kullanılır.
 * Puan durumundan hesap (from):
 * - Lig ortalaması: iç saha maçlarında atılan gol / iç saha maçı (LH) ve deplasman maçlarında atılan gol / deplasman maçı (LA).
 * - Ev λ = LH × (ev sahibinin iç sahada attığı gol oranı / LH) × (deplasman takımının deplasmanda yediği gol oranı / LH); deplasman λ aynı şekilde LA ile.
 * - Az maçlı takımın oranı lig ortalamasına (1) doğru çekilir: ağırlık = maç / (maç + goalBaselineShrinkMatches).
 * - Puan durumu yoksa (kupa, eleme) ya da ligde yeterli iç saha maçı yoksa null: model tek başına çalışır.
 * Model bu değeri istemde görür ve sınırlı sapabilir (anchor).
 *
 * @param home Ev sahibi gol beklentisi
 * @param away Deplasman gol beklentisi
 * @param leagueHome Ligde iç saha maçı başına ev sahibi golü
 * @param leagueAway Ligde deplasman maçı başına deplasman golü
 * @param leagueMatches Ortalamaların dayandığı maç sayısı
 * @param source Hesabın kaynağı (SEASON, CUP, STANDINGS); istem metni ve kupa sapma payı buna göre seçilir
 * @param homeElo Ev sahibinin Elo puanı; puan durumundan hesapta null
 * @param awayElo Deplasman takımının Elo puanı; puan durumundan hesapta null
 * @param usesXg Hesapta en az bir maçın xG'si kullanıldı mı
 * @param firstHalf Maçtaki toplam ilk yarı golü beklentisi; hesaplanamadıysa null
 * @param corners Maçtaki toplam korner beklentisi; hesaplanamadıysa null
 * @param yellowCards Maçtaki toplam sarı kart beklentisi; hesaplanamadıysa null
 * @param absencesApplied Kesin eksiklerin ya da resmi 11'in payı hesaba katıldı mı (withAbsences)
 * @param adjustments Uygulanan diğer düzeltmeler (tarafsız saha, seyircisiz maç, aradaki maçlar, derbi, hakem, rövanş); istemde beklentinin yanına yazılır
 */
public record GoalBaseline(double home, double away, double leagueHome, double leagueAway, int leagueMatches, String source, Integer homeElo,
                           Integer awayElo, boolean usesXg, Double firstHalf, Double corners, Double yellowCards, boolean absencesApplied,
                           List<String> adjustments) {

    public static final String SEASON = "season";
    public static final String CUP = "cup";
    public static final String STANDINGS = "standings";

    // Sarı kart beklentisine hakemin ortalaması katıldıysa adjustments'a yazılan not (SeasonRatings).
    public static final String REFEREE_INCLUDED = "sarı kartta hakemin ortalaması dahil";

    private static final String REASON = "Takımların sezon verisinden hesaplandı.";
    private static final String REASON_EN = "Calculated from the teams' season data.";

    /**
     * Düzeltme uygulanmamış beklenti.
     */
    public GoalBaseline(double home, double away, double leagueHome, double leagueAway, int leagueMatches, String source, Integer homeElo,
                        Integer awayElo, boolean usesXg, Double firstHalf, Double corners, Double yellowCards, boolean absencesApplied) {
        this(home, away, leagueHome, leagueAway, leagueMatches, source, homeElo, awayElo, usesXg, firstHalf, corners, yellowCards, absencesApplied,
            List.of());
    }

    /**
     * Puan durumundan hesaplanan beklenti.
     */
    public GoalBaseline(double home, double away, double leagueHome, double leagueAway, int leagueMatches) {
        this(home, away, leagueHome, leagueAway, leagueMatches, STANDINGS, null, null, false, null, null, null, false);
    }

    /**
     * Eksik oyuncuların ve resmi 11'in etkisini gol beklentisine yansıtır (AbsenceImpact, LineupStrength); ilk yarı beklentisi aynı oranda değişir.
     *
     * @param homeFactor Ev sahibinin çarpanı
     * @param awayFactor Deplasman takımının çarpanı
     * @return Düzeltilmiş beklenti; iki çarpan da 1 ise aynı nesne
     */
    public GoalBaseline withAbsences(double homeFactor, double awayFactor) {
        return homeFactor == 1 && awayFactor == 1 ? this : scale(homeFactor, awayFactor, true, adjustments);
    }

    /**
     * Ev sahibi avantajını azaltır ya da kaldırır (tarafsız saha, seyircisiz maç; VenueEffect). Toplam gol yaklaşık aynı kalır.
     *
     * @param share Avantajın kalan payı; 0 = tarafsız saha
     * @param reason İsteme yazılacak neden
     * @return Düzeltilmiş beklenti
     */
    public GoalBaseline withHomeAdvantage(double share, String reason) {
        if (share >= 1 || leagueHome <= 0 || leagueAway <= 0) {
            return this;
        }

        double factor = Math.pow(leagueHome / leagueAway, -(1 - Math.max(share, 0)) / 2);

        return scale(factor, 1 / factor, absencesApplied, with(reason));
    }

    /**
     * Aradaki maçların etkisi (HeadToHead.factor): ev sahibininki çarpılır, deplasmanınki bölünür.
     * Yalnızca lig maçı verisinden hesapta ölçüldü, diğerlerinde uygulanmaz.
     *
     * @param factor Ev sahibinin çarpanı
     * @return Düzeltilmiş beklenti
     */
    public GoalBaseline withHeadToHead(double factor) {
        return !SEASON.equals(source) || factor == 1 || factor <= 0 ? this : scale(factor, 1 / factor, absencesApplied, with("aradaki maçlar dahil"));
    }

    /**
     * Büyük rekabette (Derbies) sarı kart beklentisini artırır.
     *
     * @param cardFactor Artış oranı (0,25 = %25)
     * @return Düzeltilmiş beklenti; sarı kart beklentisi yoksa aynı nesne
     */
    public GoalBaseline withDerby(double cardFactor) {
        return yellowCards == null || cardFactor <= 0 ? this : new GoalBaseline(home, away, leagueHome, leagueAway, leagueMatches, source, homeElo, awayElo,
            usesXg, firstHalf, corners, PoissonMath.round(yellowCards * (1 + cardFactor), 2), absencesApplied,
            with("derbi: sarı kart beklentisi artırıldı"));
    }

    /**
     * UEFA rövanşında ilk maçta geride kalan takımın gol beklentisini artırır (SecondLeg.factors).
     *
     * @param homeFactor Ev sahibinin çarpanı
     * @param awayFactor Deplasman takımının çarpanı
     * @return Düzeltilmiş beklenti; iki çarpan da 1 ise aynı nesne
     */
    public GoalBaseline withSecondLeg(double homeFactor, double awayFactor) {
        return homeFactor == 1 && awayFactor == 1 ? this : scale(homeFactor, awayFactor, absencesApplied, with("rövanş: ilk maçın skoru dahil"));
    }

    /**
     * Şampiyonluğu garantilemiş takımın rakibinin gol beklentisini artırır (SeasonStakes.concedeFactor).
     *
     * @param homeFactor Ev sahibinin çarpanı (deplasman takımı şampiyon olduysa 1'den büyük)
     * @param awayFactor Deplasman takımının çarpanı
     * @return Düzeltilmiş beklenti; iki çarpan da 1 ise aynı nesne
     */
    public GoalBaseline withChampion(double homeFactor, double awayFactor) {
        return homeFactor == 1 && awayFactor == 1 ? this
            : scale(homeFactor, awayFactor, absencesApplied, with("şampiyonluğu garantileyen takım: rakibin gol beklentisi artırıldı"));
    }

    private List<String> with(String reason) {
        return Stream.concat(adjustments.stream(), Stream.of(reason)).toList();
    }

    // Gol beklentilerini çarpar; ilk yarı beklentisi toplamla aynı oranda değişir.
    private GoalBaseline scale(double homeFactor, double awayFactor, boolean withAbsences, List<String> reasons) {
        double newHome = home * homeFactor;
        double newAway = away * awayFactor;
        Double newFirstHalf = firstHalf != null && home + away > 0
            ? Double.valueOf(PoissonMath.round(firstHalf * (newHome + newAway) / (home + away), 2))
            : firstHalf;

        return new GoalBaseline(PoissonMath.round(newHome, 2), PoissonMath.round(newAway, 2), leagueHome, leagueAway, leagueMatches, source, homeElo,
            awayElo, usesXg, newFirstHalf, corners, yellowCards, withAbsences, reasons);
    }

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
     * İlk yarı golü, korner ve sarı kart beklentisi varsa modelin değeri onların ±statsDeviation aralığına çekilir; modelin vermediği metrik eklenmez.
     *
     * @param response Modelin cevabı
     * @param maxDeviation En fazla sapma oranı (0,2 = %20)
     * @param statsDeviation İlk yarı golü, korner ve sarı kart için en fazla sapma oranı
     * @return Düzeltilmiş cevap
     */
    public AiStatsResponse anchor(AiStatsResponse response, double maxDeviation, double statsDeviation) {
        double deviation = Math.max(0, Math.min(1, maxDeviation));
        Double aiHome = expected(response.homeGoals());
        Double aiAway = expected(response.awayGoals());
        double anchoredHome = clamp(aiHome, home, deviation);
        double anchoredAway = clamp(aiAway, away, deviation);

        AiMetric aiFirstHalfGoals = response.firstHalfGoals();
        Double aiFirstHalf = expected(aiFirstHalfGoals);
        if (aiFirstHalf != null && aiHome != null && aiAway != null && aiHome + aiAway > 0) {
            double scaled = PoissonMath.round(aiFirstHalf * (anchoredHome + anchoredAway) / (aiHome + aiAway), 2);
            aiFirstHalfGoals = new AiMetric(scaled, aiFirstHalfGoals.reasoning(), aiFirstHalfGoals.reasoningEn());
        }

        double statsLimit = Math.max(0, Math.min(1, statsDeviation));
        Double firstHalfBaseline = firstHalf != null && home + away > 0
            ? Double.valueOf(firstHalf * (anchoredHome + anchoredAway) / (home + away))
            : firstHalf;

        return new AiStatsResponse(response.summary(), response.summaryEn(), metric(response.homeGoals(), anchoredHome),
            metric(response.awayGoals(), anchoredAway), limit(aiFirstHalfGoals, firstHalfBaseline, statsLimit), limit(response.corners(), corners, statsLimit),
            limit(response.yellowCards(), yellowCards, statsLimit), response.redCards(), response.penalties());
    }

    private static AiMetric limit(AiMetric original, Double baseline, double deviation) {
        return original == null || original.expected() == null || baseline == null
            ? original
            : new AiMetric(clamp(original.expected(), baseline, deviation), original.reasoning(), original.reasoningEn());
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

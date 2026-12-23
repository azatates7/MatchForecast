package com.matchforecast.backendv2.forecasts.engine;

import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.function.Function;
import java.util.function.Predicate;
import java.util.stream.Stream;

import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.matches.FixtureStats;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.referees.RefereeRecords;
import com.matchforecast.backendv2.referees.RefereeRecords.RefereeFixture;

/**
 * Ligin bu ve önceki sezon bitmiş maçlarından gol, korner, sarı kart ve ilk yarı golü beklentisi (GoalBaseline); v1'deki SeasonRatings ile aynı hesap.
 * - Son maçlar daha ağır: maçın ağırlığı goalBaselineHalfLifeDays günde yarıya iner. Önceki sezon da girer, ağırlığı kendiliğinden düşer.
 * - XG: maçın golü yerine (1 - goalBaselineXgWeight) × gol + goalBaselineXgWeight × xG sayılır; xG'si olmayan maçta yalnızca gol.
 * - Hücum / savunma oranı: takımın attığı (yediği), o sahadaki lig ortalamasına bölünür; az maçta 1'e çekilir (goalBaselineShrinkMatches).
 * - Rakip gücü: aynı maçlardan Elo hesaplanır; beklenti, Elo'dan çıkan beklentiyle goalBaselineEloWeight oranında (geometrik) karıştırılır.
 * - Hakem: sarı kart beklentisi, hakemin aynı ligde yönettiği maçların ortalamasıyla da çarpılır (takımlarla aynı yumuşatma, statsShrinkMatches).
 * - Kupa ve Avrupa maçı: takımların kendi ligindeki Elo'su lig farkıyla (LeagueStrength) karşılaştırılır; korner ve kart hesaplanmaz.
 * Katsayıların ölçümü docs/forecast-model.md'de.
 */
public final class SeasonRatings {

    private static final double START_RATING = 1500;
    // Lige yeni çıkan takım ortalamanın biraz altında başlar.
    private static final double PROMOTED_RATING = 1420;
    private static final double HOME_ADVANTAGE = 60;
    private static final double K_FACTOR = 20;
    // Yeni sezonda puanın bu kadarı ortalamaya döner (transferler).
    private static final double SEASON_REGRESSION = 0.33;
    // Bu kadar Elo farkı, gol beklentisini 10 katına çıkarır (300 puan ≈ 2 kat).
    private static final double GOAL_SCALE = 1000;
    // Kupa maçında takımların liglerinden bağımsız ortalama goller.
    private static final double CUP_HOME_GOALS = 1.55;
    private static final double CUP_AWAY_GOALS = 1.25;
    private static final double MILLIS_PER_DAY = 86_400_000.0;

    private static final Duration SAME_MATCH = Duration.ofMinutes(30);

    private SeasonRatings() {
    }

    private record Played(int id, double weight, int home, int away, int homeGoals, int awayGoals, Integer firstHalf, boolean sameReferee) {

        boolean has(int team) {
            return home == team || away == team;
        }
    }

    private record Rates(double attack, double defence) {
    }

    private record Known(Played match, double value) {
    }

    /**
     * Lig maçı için beklentiler.
     *
     * @param match Maç; yalnızca başlama saatinden önceki maçlar sayılır
     * @param current Ligin bu sezon bitmiş maçları
     * @param previous Ligin önceki sezon bitmiş maçları; yoksa boş
     * @param stats Maç numarasına göre istatistikler; eksik olabilir
     * @param options Tahmin ayarları
     * @return Beklenti; takım numarası yoksa, takımlardan birinin maçı yoksa ya da ligde yeterli maç yoksa null
     */
    public static GoalBaseline forLeague(MatchSummary match, List<RefereeFixture> current, List<RefereeFixture> previous,
                                         Map<Integer, FixtureStats> stats, ForecastProperties options) {
        if (match.homeTeamId() == null || match.awayTeamId() == null) {
            return null;
        }

        int homeId = match.homeTeamId();
        int awayId = match.awayTeamId();
        double halfLife = Math.max(1, options.goalBaselineHalfLifeDays());
        List<Played> played = before(Stream.concat(previous.stream(), current.stream()).toList(), match.kickoff()).stream()
            .map(f -> new Played(f.fixtureId(), Math.pow(0.5, Duration.between(f.kickoff(), match.kickoff()).toMillis() / MILLIS_PER_DAY / halfLife),
                f.homeTeamId(), f.awayTeamId(), f.homeGoals(), f.awayGoals(),
                f.firstHalfHome() == null || f.firstHalfAway() == null ? null : Integer.valueOf(f.firstHalfHome() + f.firstHalfAway()),
                match.referee() != null && f.referee() != null && RefereeRecords.sameReferee(match.referee(), f.referee())))
            .toList();
        if (played.size() < Math.max(1, options.goalBaselineMinLeagueMatches()) || played.stream().noneMatch(p -> p.has(homeId))
            || played.stream().noneMatch(p -> p.has(awayId))) {
            return null;
        }

        double weight = played.stream().mapToDouble(Played::weight).sum();
        double leagueHome = played.stream().mapToDouble(p -> p.weight() * p.homeGoals()).sum() / weight;
        double leagueAway = played.stream().mapToDouble(p -> p.weight() * p.awayGoals()).sum() / weight;
        if (leagueHome <= 0 || leagueAway <= 0) {
            return null;
        }

        double xgWeight = clamp(options.goalBaselineXgWeight());
        Rates home = rates(homeId, played, stats, leagueHome, leagueAway, xgWeight, options.goalBaselineShrinkMatches());
        Rates away = rates(awayId, played, stats, leagueHome, leagueAway, xgWeight, options.goalBaselineShrinkMatches());
        Map<Integer, Double> ratings = elo(current, previous, match.kickoff());
        double homeElo = ratings.getOrDefault(homeId, START_RATING);
        double awayElo = ratings.getOrDefault(awayId, START_RATING);
        double factor = Math.pow(10, (homeElo - awayElo) / GOAL_SCALE);
        double eloWeight = clamp(options.goalBaselineEloWeight());
        boolean usesXg = xgWeight > 0 && played.stream().anyMatch(p -> hasXg(stats.get(p.id())));

        Function<Played, Integer> yellow = p -> stats.get(p.id()) == null ? null : stats.get(p.id()).yellowCards();
        boolean refereeKnown = played.stream().anyMatch(p -> p.sameReferee() && yellow.apply(p) != null);
        Double yellowCards = total(played, homeId, awayId, yellow, options, refereeKnown);

        return new GoalBaseline(
            mix(leagueHome * home.attack() * away.defence(), leagueHome * factor, eloWeight),
            mix(leagueAway * away.attack() * home.defence(), leagueAway / factor, eloWeight),
            PoissonMath.round(leagueHome, 2), PoissonMath.round(leagueAway, 2), played.size(), GoalBaseline.SEASON,
            (int) Math.rint(homeElo), (int) Math.rint(awayElo), usesXg,
            total(played, homeId, awayId, Played::firstHalf, options, false),
            total(played, homeId, awayId, p -> stats.get(p.id()) == null ? null : stats.get(p.id()).corners(), options, false),
            yellowCards, false, refereeKnown && yellowCards != null ? List.of(GoalBaseline.REFEREE_INCLUDED) : List.of());
    }

    /**
     * Farklı liglerden (ya da kupada karşılaşan) iki takım için yalnızca Elo'dan gol beklentisi.
     *
     * @param homeElo Ev sahibinin lig farkı eklenmiş Elo'su
     * @param awayElo Deplasman takımının lig farkı eklenmiş Elo'su
     * @return Beklenti
     */
    public static GoalBaseline forCup(double homeElo, double awayElo) {
        double factor = Math.pow(10, (homeElo - awayElo) / GOAL_SCALE);

        return new GoalBaseline(PoissonMath.round(CUP_HOME_GOALS * factor, 2), PoissonMath.round(CUP_AWAY_GOALS / factor, 2), CUP_HOME_GOALS,
            CUP_AWAY_GOALS, 0, GoalBaseline.CUP, (int) Math.rint(homeElo), (int) Math.rint(awayElo), false, null, null, null, false);
    }

    /**
     * Takımların maç anındaki Elo puanı (ligin ortalaması yaklaşık 1500).
     *
     * @param current Ligin bu sezon bitmiş maçları
     * @param previous Ligin önceki sezon bitmiş maçları; yoksa boş
     * @param before Bu andan önceki maçlar sayılır
     * @return Takım numarasına göre puan
     */
    public static Map<Integer, Double> elo(List<RefereeFixture> current, List<RefereeFixture> previous, OffsetDateTime before) {
        Map<Integer, Double> ratings = new HashMap<>();
        List<RefereeFixture> earlier = before(previous, before);
        play(ratings, earlier, START_RATING);
        if (!earlier.isEmpty()) {
            ratings.replaceAll((team, rating) -> START_RATING + (rating - START_RATING) * (1 - SEASON_REGRESSION));
        }

        play(ratings, before(current, before), earlier.isEmpty() ? START_RATING : PROMOTED_RATING);

        return ratings;
    }

    private static void play(Map<Integer, Double> ratings, List<RefereeFixture> fixtures, double start) {
        for (RefereeFixture fixture : fixtures) {
            double home = ratings.getOrDefault(fixture.homeTeamId(), start);
            double away = ratings.getOrDefault(fixture.awayTeamId(), start);
            int difference = fixture.homeGoals() - fixture.awayGoals();
            double expected = 1 / (1 + Math.pow(10, -(home + HOME_ADVANTAGE - away) / 400));
            double actual = difference > 0 ? 1 : difference == 0 ? 0.5 : 0;
            // Farklı galibiyet daha çok puan taşır (World Football Elo ölçeği).
            int goals = Math.abs(difference);
            double margin = goals < 2 ? 1 : goals == 2 ? 1.5 : (11 + goals) / 8.0;
            double change = K_FACTOR * margin * (actual - expected);
            ratings.put(fixture.homeTeamId(), home + change);
            ratings.put(fixture.awayTeamId(), away - change);
        }
    }

    // Başlama anından önce bitmiş, takımları ve skoru bilinen maçlar; eskiden yeniye.
    private static List<RefereeFixture> before(List<RefereeFixture> fixtures, OffsetDateTime kickoff) {
        OffsetDateTime limit = kickoff.minus(SAME_MATCH);

        return fixtures.stream()
            .filter(f -> f.kickoff().isBefore(limit) && f.homeTeamId() != null && f.awayTeamId() != null && f.homeGoals() != null && f.awayGoals() != null)
            .sorted(Comparator.comparing(f -> f.kickoff().toInstant()))
            .toList();
    }

    private static Rates rates(int team, List<Played> played, Map<Integer, FixtureStats> stats, double leagueHome, double leagueAway, double xgWeight,
                               double shrinkMatches) {
        double scored = 0;
        double conceded = 0;
        double expectedScored = 0;
        double expectedConceded = 0;
        double sum = 0;
        for (Played match : played) {
            if (!match.has(team)) {
                continue;
            }

            double home = match.homeGoals();
            double away = match.awayGoals();
            FixtureStats stat = stats.get(match.id());
            if (hasXg(stat)) {
                home = (1 - xgWeight) * home + xgWeight * stat.homeXg();
                away = (1 - xgWeight) * away + xgWeight * stat.awayXg();
            }

            boolean isHome = match.home() == team;
            scored += match.weight() * (isHome ? home : away);
            conceded += match.weight() * (isHome ? away : home);
            expectedScored += match.weight() * (isHome ? leagueHome : leagueAway);
            expectedConceded += match.weight() * (isHome ? leagueAway : leagueHome);
            sum += match.weight();
        }

        double share = sum / (sum + Math.max(0, shrinkMatches));

        return new Rates(1 + (scored / expectedScored - 1) * share, 1 + (conceded / expectedConceded - 1) * share);
    }

    // Maçtaki toplam (korner, sarı kart, ilk yarı golü): lig ortalaması × iki takımın maçlarındaki sapma. Takım etkisi zayıf olduğu için güçlü biçimde ortalamaya çekilir (statsShrinkMatches).
    // Sarı kartta hakemin yönettiği maçların sapması da aynı yolla çarpılır (withReferee).
    private static Double total(List<Played> played, int homeId, int awayId, Function<Played, Integer> value, ForecastProperties options,
                                boolean withReferee) {
        List<Known> known = new ArrayList<>();
        for (Played match : played) {
            Integer number = value.apply(match);
            if (number != null) {
                known.add(new Known(match, number));
            }
        }

        if (known.size() < Math.max(1, options.goalBaselineMinLeagueMatches())) {
            return null;
        }

        double average = known.stream().mapToDouble(k -> k.match().weight() * k.value()).sum() / known.stream().mapToDouble(k -> k.match().weight()).sum();
        if (average <= 0) {
            return null;
        }

        double shrink = Math.max(0, options.statsShrinkMatches());

        return PoissonMath.round(average * ratio(p -> p.has(homeId), known, average, shrink) * ratio(p -> p.has(awayId), known, average, shrink)
            * (withReferee ? ratio(Played::sameReferee, known, average, shrink) : 1), 2);
    }

    private static double ratio(Predicate<Played> counts, List<Known> known, double average, double shrink) {
        List<Known> own = known.stream().filter(k -> counts.test(k.match())).toList();
        double weight = own.stream().mapToDouble(k -> k.match().weight()).sum();
        if (weight <= 0) {
            return 1;
        }

        double sum = own.stream().mapToDouble(k -> k.match().weight() * k.value()).sum();

        return 1 + (sum / weight / average - 1) * weight / (weight + shrink);
    }

    private static boolean hasXg(FixtureStats stat) {
        return stat != null && stat.homeXg() != null && stat.awayXg() != null;
    }

    private static double mix(double rate, double elo, double eloWeight) {
        return PoissonMath.round(Math.pow(Math.max(rate, 0.1), 1 - eloWeight) * Math.pow(elo, eloWeight), 2);
    }

    private static double clamp(double value) {
        return Math.max(0, Math.min(1, value));
    }
}

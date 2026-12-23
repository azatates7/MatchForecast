package com.matchforecast.backendv2.jobs;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.List;
import java.util.Set;

import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;

/**
 * Gece analizinin maç seçimi; v1'deki SelectTargets kuralları.
 */
class DailyForecastTargetsTest {

    private static final LocalDate DAY = LocalDate.of(2026, 12, 20);
    private static final OffsetDateTime NOW = OffsetDateTime.parse("2026-12-19T23:45:00+03:00");

    private static MatchSummary match(int id, String country, String league, String kickoff, String status, Integer homeId) {
        return new MatchSummary(id, OffsetDateTime.parse(kickoff), league, country, "H" + id, "A" + id, status, null, null, null, null, null, homeId,
            null, null, null, null, null, null, null, null, null);
    }

    @Test
    void targetDayStartsAnHourEarly() {
        assertThat(DailyForecastTargets.targetDay(OffsetDateTime.parse("2026-12-19T23:45:00+03:00"))).isEqualTo(DAY);
        assertThat(DailyForecastTargets.targetDay(OffsetDateTime.parse("2026-12-20T00:15:00+03:00"))).isEqualTo(DAY);
        assertThat(DailyForecastTargets.targetDay(OffsetDateTime.parse("2026-12-20T12:15:00+03:00"))).isEqualTo(DAY);
    }

    @Test
    void popularLeaguesUseCountryAndLeague() {
        assertThat(PopularLeagues.rank("Italy", "Super Cup")).isEqualTo(15);
        assertThat(PopularLeagues.rank("England", "EFL Trophy")).isEqualTo(17);
        assertThat(PopularLeagues.rank("Egypt", "Super Cup")).isNull();
    }

    @Test
    void domesticFirstThenPopularLeaguesByRankAndLimits() {
        List<MatchSummary> all = List.of(
            match(1, "England", "Premier League", "2026-12-20T18:00:00+03:00", "NS", null),
            match(2, "Turkey", "Süper Lig", "2026-12-20T20:00:00+03:00", "NS", null),
            match(3, "World", "UEFA Champions League", "2026-12-20T22:00:00+03:00", "NS", null),
            match(4, "Turkey", "Süper Lig", "2026-12-20T17:00:00+03:00", "NS", null),
            match(5, "Armenia", "Premier League", "2026-12-20T15:00:00+03:00", "NS", null),
            match(6, "Saudi-Arabia", "Pro League", "2026-12-20T19:00:00+03:00", "NS", 2939),
            match(7, "Saudi-Arabia", "Club Friendlies", "2026-12-20T19:00:00+03:00", "NS", 2939),
            match(8, "Turkey", "Süper Lig", "2026-12-21T00:30:00+03:00", "NS", null),
            match(9, "Spain", "La Liga", "2026-12-20T21:00:00+03:00", "PST", null));

        List<MatchSummary> targets = DailyForecastTargets.select(all, DAY, 1, Set.of(2939), NOW, 40);

        // Süper Lig ve popüler takım (saat sırasıyla), sonra popüler liglerden 1 maç (en üst sıradaki lig: Şampiyonlar Ligi).
        assertThat(targets).extracting(MatchSummary::id).containsExactly(4, 6, 2, 3);
        assertThat(DailyForecastTargets.select(all, DAY, 10, Set.of(), NOW, 3)).extracting(MatchSummary::id).containsExactly(4, 2, 3);
    }
}
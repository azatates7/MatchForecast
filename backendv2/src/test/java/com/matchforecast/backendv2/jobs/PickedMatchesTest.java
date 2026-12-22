package com.matchforecast.backendv2.jobs;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.List;
import java.util.Set;

import com.matchforecast.backendv2.matches.GuestLeague;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;

/**
 * "Günün popüler maçları": kayıtlı seçimin bugünkü kurallarla süzülmesi (v1'deki PickedAsync).
 */
class PickedMatchesTest {

    private static final LocalDate DAY = LocalDate.of(2026, 12, 21);

    private static MatchSummary match(int id, String kickoff, String country, String league, int home, int away) {
        return new MatchSummary(id, OffsetDateTime.parse(kickoff), league, country, "H" + id, "A" + id, "NS", null, null, null, null, null, home, away,
            null, null, null, null, null, null, null, null);
    }

    private static final List<MatchSummary> MATCHES = List.of(
        match(1, "2026-12-20T23:30:00+03:00", "Spain", "La Liga", 1, 2),
        match(2, "2026-12-20T23:30:00+03:00", "Poland", "Ekstraklasa", 3, 4),
        match(3, "2026-12-21T20:00:00+03:00", "England", "Premier League", 5, 6),
        match(4, "2026-12-21T21:00:00+03:00", "Poland", "Ekstraklasa", 7, 8),
        match(5, "2026-12-21T19:00:00+03:00", "Turkey", "Süper Lig", 9, 10),
        match(6, "2026-12-21T17:00:00+03:00", "Poland", "Ekstraklasa", 645, 11));

    @Test
    void savedPickIsFilteredAndCompleted() {
        PickedMatches.Picked picked = PickedMatches.pick(List.of(3, 4, 99), MATCHES, DAY, Set.of(645), false, GuestLeague.HOME);

        // 1: dünden süren popüler lig maçı başa; 4: artık uygun değil; 99: listede yok (bitmiş), kalır; 6 ve 5: kontenjansız, saat sırasıyla sona.
        assertThat(picked.ids()).containsExactly(1, 3, 99, 6, 5);
        assertThat(picked.popularTeamFixtures()).containsExactly(6);
    }

    @Test
    void guestSeesOnlyItsLeague() {
        List<MatchSummary> today = MATCHES.subList(2, 6);

        PickedMatches.Picked picked = PickedMatches.pick(List.of(3, 99), today, DAY, Set.of(645), true, GuestLeague.HOME);

        assertThat(picked.ids()).containsExactly(5);
    }
}
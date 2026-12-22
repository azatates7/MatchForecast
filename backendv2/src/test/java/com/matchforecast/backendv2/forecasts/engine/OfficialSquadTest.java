package com.matchforecast.backendv2.forecasts.engine;

import static org.assertj.core.api.Assertions.assertThat;

import java.util.List;

import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import org.junit.jupiter.api.Test;

/**
 * Eksik listesinin resmi maç kadrosuyla uzlaştırılması.
 */
class OfficialSquadTest {

    private static final String TEAM = "Galatasaray";

    private static LineupPlayer player(String name, Integer id) {
        return new LineupPlayer(name, null, null, id, null);
    }

    private static TeamAbsence absence(String name, String status, Integer id) {
        return new TeamAbsence(TEAM, name, status, new LocalizedText("Diz", "Knee"), id, null, null, null);
    }

    private static List<TeamAbsence> reconcile(List<TeamAbsence> absences, String kind, List<LineupPlayer> starters, List<LineupPlayer> bench) {
        AbsenceReport report = AbsenceReport.unavailable().withPlayers(absences);

        return OfficialSquad.reconcile(report, List.of(new TeamLineup(TEAM, null, starters, kind, null, bench))).players();
    }

    @Test
    void playersInTheSquadAreNoLongerAbsent() {
        List<TeamAbsence> players = reconcile(
            List.of(absence("Mauro Icardi", TeamAbsence.INJURED, 9), absence("Barış Alper Yılmaz", TeamAbsence.DOUBTFUL, null),
                absence("Davinson Sánchez", TeamAbsence.INJURED, null)),
            TeamLineup.OFFICIAL, List.of(player("M. İcardi", 9)), List.of(player("B. Yilmaz", 53)));

        assertThat(players).extracting(TeamAbsence::player).containsExactly("Davinson Sánchez");
    }

    @Test
    void doubtfulPlayerLeftOutIsNotInSquadOnlyWhenBenchIsKnown() {
        List<TeamAbsence> doubtful = List.of(absence("Mauro Icardi", TeamAbsence.DOUBTFUL, 9));
        List<LineupPlayer> starters = List.of(player("F. Muslera", 1));

        TeamAbsence leftOut = reconcile(doubtful, TeamLineup.OFFICIAL, starters, List.of(player("G. Güvenç", 2))).get(0);

        assertThat(leftOut.status()).isEqualTo(TeamAbsence.NOT_IN_SQUAD);
        assertThat(leftOut.reason()).isEqualTo(new LocalizedText("Maç kadrosuna alınmadı", "Left out of the matchday squad"));
        assertThat(reconcile(doubtful, TeamLineup.OFFICIAL, starters, null)).isEqualTo(doubtful);
    }

    @Test
    void sameSurnameWithDifferentInitialOrIdIsNotTheSamePlayer() {
        List<TeamAbsence> absences = List.of(absence("A. Yılmaz", TeamAbsence.INJURED, null), absence("B. Yılmaz", TeamAbsence.INJURED, 7));

        assertThat(reconcile(absences, TeamLineup.OFFICIAL, List.of(player("B. Yılmaz", 53)), null)).isEqualTo(absences);
    }

    @Test
    void probableLineupChangesNothing() {
        List<TeamAbsence> absences = List.of(absence("Mauro Icardi", TeamAbsence.INJURED, 9));

        assertThat(reconcile(absences, TeamLineup.PROBABLE, List.of(player("M. Icardi", 9)), null)).isEqualTo(absences);
    }
}

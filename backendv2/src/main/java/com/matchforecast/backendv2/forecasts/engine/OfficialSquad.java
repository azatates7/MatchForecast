package com.matchforecast.backendv2.forecasts.engine;

import java.util.ArrayList;
import java.util.List;

import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.TeamLineup;

/**
 * Eksik oyuncu listesini açıklanan resmi maç kadrosuyla (ilk 11 + yedekler) uzlaştırır; v1'deki OfficialSquad ile aynı kurallar.
 * - Resmi kadroda olan oyuncu eksik listesinden çıkar (araştırma saatler önce yapılmış olabilir, resmi kadro kesindir).
 * - Şüpheli oyuncu kadroda yoksa NotInSquad olur; yedekler bilinmiyorsa şüpheli olduğu gibi kalır.
 * - Eşleştirme önce oyuncu numarasıyla; iki tarafın da numarası biliniyorsa yalnızca onunla, değilse adla (SquadMatcher).
 * - Resmi 11'i olmayan takımın eksikleri değişmez.
 */
public final class OfficialSquad {

    private static final LocalizedText LEFT_OUT = new LocalizedText("Maç kadrosuna alınmadı", "Left out of the matchday squad");

    private OfficialSquad() {
    }

    /**
     * @param report Eksik oyuncu raporu; null olabilir
     * @param lineups Kadrolar; null olabilir
     * @return Uzlaştırılmış rapor; değişecek bir şey yoksa raporun kendisi
     */
    public static AbsenceReport reconcile(AbsenceReport report, List<TeamLineup> lineups) {
        if (report == null || report.players() == null || report.players().isEmpty() || lineups == null || lineups.isEmpty()) {
            return report;
        }

        List<TeamAbsence> players = new ArrayList<>();
        for (TeamAbsence absence : report.players()) {
            TeamLineup official = lineups.stream()
                .filter(l -> l.team().equals(absence.team()) && TeamLineup.OFFICIAL.equals(l.kind()) && !l.players().isEmpty())
                .findFirst()
                .orElse(null);
            if (official == null) {
                players.add(absence);
            } else if (!inSquad(absence, official)) {
                boolean benchKnown = official.substitutes() != null && !official.substitutes().isEmpty();
                players.add(TeamAbsence.DOUBTFUL.equals(absence.status()) && benchKnown ? absence.with(TeamAbsence.NOT_IN_SQUAD, LEFT_OUT) : absence);
            }
        }

        return report.withPlayers(players);
    }

    private static boolean inSquad(TeamAbsence absence, TeamLineup official) {
        List<LineupPlayer> squad = new ArrayList<>(official.players());
        if (official.substitutes() != null) {
            squad.addAll(official.substitutes());
        }

        if (absence.playerId() != null && squad.stream().anyMatch(p -> absence.playerId().equals(p.playerId()))) {
            return true;
        }

        // Numarası bilinen eksik, numarası bilinen başka bir oyuncuyla adından eşleştirilmez.
        List<LineupPlayer> candidates = squad.stream().filter(p -> absence.playerId() == null || p.playerId() == null).toList();
        LineupPlayer match = SquadMatcher.find(absence.player(), candidates);

        return match != null && sameInitial(absence.player(), match.name());
    }

    // Tek adaylı soyadı eşleşmesinde adın baş harfi de tutmalı ("A. Yılmaz" sakat, "B. Yılmaz" ilk 11'de); tek adla yazılan oyuncuda baş harf aranmaz.
    private static boolean sameInitial(String first, String second) {
        String a = first.strip();
        String b = second.strip();
        if (!a.contains(" ") || !b.contains(" ")) {
            return true;
        }

        return SquadMatcher.withoutAccents(a.substring(0, 1)).equals(SquadMatcher.withoutAccents(b.substring(0, 1)));
    }
}

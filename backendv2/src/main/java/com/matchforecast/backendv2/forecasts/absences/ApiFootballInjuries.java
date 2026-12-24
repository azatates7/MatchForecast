package com.matchforecast.backendv2.forecasts.absences;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Objects;
import java.util.Set;
import java.util.stream.Collectors;
import java.util.stream.Stream;

import com.matchforecast.backendv2.forecasts.engine.SquadMatcher;
import com.matchforecast.backendv2.matches.Squads.FixtureInjury;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;

/**
 * API-Football'un maça özel eksik listesi Gemini aramasını tamamlar; v1'deki ApiFootballInjuries ile aynı kurallar.
 * - Durum: kart / ceza gerekçesi => Suspended; diğer "Missing Fixture" => Injured; "Questionable" => Doubtful.
 * - Birleştirme: Gemini'nin bulduğu oyuncu korunur (gerekçesi daha ayrıntılı); API'de cezalı görünen oyuncu Suspended yapılır (ceza kesindir). Gemini'de olmayan oyuncu eklenir.
 * - İstem: liste Gemini'ye de verilir; muhtemel 11'e bu oyuncuları koymaz.
 */
final class ApiFootballInjuries {

    private ApiFootballInjuries() {
    }

    /**
     * @param injuries API kayıtları
     * @param match Maç
     * @param squads Takım kadroları (takım adı => kadro)
     * @return Maçın iki takımının eksikleri; kadroyla eşleşene mevki, numara ve fotoğraf eklenir
     */
    static List<TeamAbsence> toAbsences(List<FixtureInjury> injuries, MatchSummary match, Map<String, List<LineupPlayer>> squads) {
        List<TeamAbsence> result = new ArrayList<>();
        for (FixtureInjury injury : injuries) {
            String team = match.homeTeamId() != null && injury.teamId() == match.homeTeamId() ? match.homeTeam()
                : match.awayTeamId() != null && injury.teamId() == match.awayTeamId() ? match.awayTeam() : null;
            if (team != null) {
                result.add(SquadMatcher.enrich(describe(team, injury), injury.playerId(), squads.getOrDefault(team, List.of())));
            }
        }

        return result;
    }

    /**
     * @param researched Araştırmanın bulduğu eksikler
     * @param api API-Football'un eksikleri
     * @param confirms Eklenen liste daha günceldir: şüpheli bilinen oyuncuyu kesin yazıyorsa o geçerlidir (maç önü haberleri)
     * @return Birleşik liste
     */
    static List<TeamAbsence> merge(List<TeamAbsence> researched, List<TeamAbsence> api, boolean confirms) {
        List<TeamAbsence> result = new ArrayList<>(researched);
        for (TeamAbsence absence : api) {
            int index = -1;
            for (int i = 0; i < result.size() && index < 0; i++) {
                index = result.get(i).team().equals(absence.team()) && same(result.get(i), absence) ? i : -1;
            }

            if (index < 0) {
                result.add(absence);
            } else if (TeamAbsence.SUSPENDED.equals(absence.status()) && !TeamAbsence.SUSPENDED.equals(result.get(index).status())) {
                result.set(index, result.get(index).with(TeamAbsence.SUSPENDED, absence.reason()));
            } else if (confirms && !TeamAbsence.DOUBTFUL.equals(absence.status()) && TeamAbsence.DOUBTFUL.equals(result.get(index).status())) {
                result.set(index, result.get(index).with(absence.status(), absence.reason()));
            }
        }

        return result;
    }

    /**
     * Son lig maçının sakatları, bu maçın kendi listesi yokken (kupa maçlarında olur): durumları bilinmediği için şüpheli yazılır.
     * Cezalar taşınmaz (o maçta çekilmiştir); o maçtan beri bir maç kadrosuna giren oyuncu alınmaz.
     *
     * @param injuries Takımın son lig maçındaki eksik listesi
     * @param since Takımın o maçtaki ve sonraki maçlardaki resmi kadroları
     * @param match Maç
     * @param squads Takım kadroları (takım adı => kadro)
     * @return Şüpheli oyuncular
     */
    static List<TeamAbsence> carried(List<FixtureInjury> injuries, List<TeamLineup> since, MatchSummary match, Map<String, List<LineupPlayer>> squads) {
        Set<Integer> played = since.stream().flatMap(l -> Stream.concat(l.players().stream(), l.substitutes() == null ? Stream.empty() : l.substitutes().stream()))
            .map(LineupPlayer::playerId).filter(Objects::nonNull).collect(Collectors.toSet());
        List<FixtureInjury> out = injuries.stream().filter(i -> i.playerId() == null || !played.contains(i.playerId())).toList();

        return toAbsences(out, match, squads).stream().filter(a -> TeamAbsence.INJURED.equals(a.status()))
            .map(a -> a.with(TeamAbsence.DOUBTFUL, LocalizedText.of(a.reason().tr() + "; son lig maçında yoktu", a.reason().en() + "; missed the last league match")))
            .toList();
    }

    /**
     * @param api API-Football'un eksikleri
     * @return Gemini'ye verilen bilgi satırları; liste boşsa boş metin
     */
    static String prompt(List<TeamAbsence> api) {
        if (api.isEmpty()) {
            return "";
        }

        return "Bu maç için bilinen eksikler (API-Football ve maç önü haberleri; players listesine al, Doubtful olanların güncel durumunu ara, "
            + "Suspended / Injured / NotInSquad olanları muhtemel 11'e koyma):\n"
            + api.stream().map(a -> "- " + a.team() + " – " + a.player() + ": " + a.status() + " (" + a.reason().tr() + ")").collect(Collectors.joining("\n"));
    }

    // Aynı oyuncu: ikisinin de numarası biliniyorsa yalnızca numarayla, değilse adla.
    private static boolean same(TeamAbsence researched, TeamAbsence api) {
        if (researched.playerId() != null && api.playerId() != null) {
            return researched.playerId().equals(api.playerId());
        }

        return SquadMatcher.sameName(api.player(), researched.player());
    }

    private static TeamAbsence describe(String team, FixtureInjury injury) {
        String reason = injury.reason() == null ? "" : injury.reason();
        String lower = reason.toLowerCase(Locale.ROOT);
        String status = TeamAbsence.SUSPENDED;
        LocalizedText text;
        if (FixtureInjury.QUESTIONABLE.equalsIgnoreCase(injury.type())) {
            status = TeamAbsence.DOUBTFUL;
            text = LocalizedText.of("Şüpheli", reason.isEmpty() ? "Doubtful" : reason);
        } else if (lower.contains("yellow")) {
            text = LocalizedText.of("Sarı kart cezası", "Yellow card suspension");
        } else if (lower.contains("red card")) {
            text = LocalizedText.of("Kırmızı kart cezası", "Red card suspension");
        } else if (lower.contains("suspend")) {
            text = LocalizedText.of("Cezalı", "Suspended");
        } else {
            status = TeamAbsence.INJURED;
            text = LocalizedText.of(injuryTr(lower), reason.isEmpty() ? "Injured" : reason);
        }

        return new TeamAbsence(team, injury.player(), status, text, null, null, null, null);
    }

    // Sık gelen gerekçelerin Türkçesi; tanınmayan için genel ifade.
    private static String injuryTr(String reason) {
        if (reason.contains("knee")) {
            return "Diz sakatlığı";
        } else if (reason.contains("hamstring")) {
            return "Arka adale sakatlığı";
        } else if (reason.contains("muscle") || reason.contains("thigh") || reason.contains("calf") || reason.contains("groin")) {
            return "Kas sakatlığı";
        } else if (reason.contains("ankle")) {
            return "Ayak bileği sakatlığı";
        } else if (reason.contains("foot")) {
            return "Ayak sakatlığı";
        } else if (reason.contains("back")) {
            return "Bel sakatlığı";
        } else if (reason.contains("shoulder")) {
            return "Omuz sakatlığı";
        } else if (reason.contains("illness") || reason.contains("virus")) {
            return "Hastalık";
        }

        return "Sakatlık";
    }
}

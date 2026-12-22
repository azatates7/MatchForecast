package com.matchforecast.backendv2.forecasts.engine;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.RefereeInfo;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import org.junit.jupiter.api.Test;

/**
 * Tahmin isteğinin satırları; beklenen metinler v1'deki ForecastPromptTests ile birebir aynı.
 */
class ForecastPromptTest {

    static final OffsetDateTime KICKOFF = OffsetDateTime.parse("2026-12-20T20:00:00+03:00");

    static MatchSummary match(String league, String round) {
        return new MatchSummary(1, KICKOFF, league, "Turkey", "Galatasaray", "Fenerbahce", "NS", null, null, null, null, null, 645, 611,
            null, null, "RAMS Park", "Istanbul", null, 203, 2026, round);
    }

    static TeamForm form(String team) {
        return new TeamForm(team, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);
    }

    private static List<String> lines(String prompt) {
        return prompt.lines().map(String::strip).toList();
    }

    @Test
    void headerAndUnavailableAbsences() {
        List<String> lines = lines(ForecastPrompt.buildUser(match("Süper Lig", null), List.of(), List.of()));

        assertThat(lines).startsWith("Maç: Galatasaray (ev) - Fenerbahce (deplasman)", "Lig: Süper Lig (Turkey)",
            "Başlama: 20 Aralık 2026 20:00", "Stat: RAMS Park (Istanbul)");
        assertThat(lines).contains("Eksik oyuncular: bilgi alınamadı.").noneMatch(l -> l.startsWith("Form (") || l.startsWith("Dinlenme"));
        assertThat(lines).last().isEqualTo("Bu maç için metriklerin beklenen değerlerini JSON olarak döndür.");
    }

    @Test
    void formLinesWithVenueAndOnlyKnownFields() {
        List<TeamForm> forms = List.of(
            new TeamForm("Galatasaray", "WWDLW", 2, 8, 2.3, 0.8, null, null, null, null, null, null, null, null, null, null, null),
            new TeamForm("Fenerbahce", null, 3, null, 1.6, null, null, null, null, null, null, null, null, null, null, null, null));

        List<String> lines = lines(ForecastPrompt.buildUser(match("Süper Lig", null), forms, List.of()));

        assertThat(lines).contains("Form (bu sezon, API-Football):",
            "- Galatasaray: son 5 maç (en yeni önce) G G B M G; ligde 2. sıra; iç sahada maç başına 2,3 gol attı, 0,8 yedi (8 maç).",
            "- Fenerbahce: ligde 3. sıra; deplasmanda maç başına 1,6 gol attı.");
    }

    @Test
    void recentMatchesWithOpponentAndScore() {
        List<TeamRecentMatch> recent = List.of(
            new TeamRecentMatch(KICKOFF.minusDays(4), "Süper Lig", "W", 0, "Samsunspor", true, 3, 1, null, null),
            new TeamRecentMatch(KICKOFF.minusDays(8), "UEFA Champions League", "D", 0, "Ajax", false, 2, 2, null, null));
        TeamForm form = new TeamForm("Galatasaray", "WD", 2, null, null, null, null, null, null, recent, null, null, null, null, null, null, null);

        assertThat(lines(ForecastPrompt.buildUser(match("Süper Lig", null), List.of(form), List.of()))).contains(
            "- Galatasaray: son 2 maç (en yeni önce) G 3-1 Samsunspor (iç saha), B 2-2 Ajax (deplasman, UEFA Champions League); ligde 2. sıra.");
    }

    @Test
    void squadValueOnlyForUefa() {
        TeamForm form = new TeamForm("Galatasaray", "WWDLW", null, null, null, null, null, null, 312_500_000L, null, null, null, null, null, null,
            null, null);

        assertThat(lines(ForecastPrompt.buildUser(match("UEFA Champions League", null), List.of(form), List.of())))
            .contains("- Galatasaray: son 5 maç (en yeni önce) G G B M G; kadro piyasa değeri 312,5 milyon €.");
        assertThat(lines(ForecastPrompt.buildUser(match("Süper Lig", null), List.of(form), List.of())))
            .contains("- Galatasaray: son 5 maç (en yeni önce) G G B M G.");
    }

    @Test
    void stageFirstLegAndTableGoals() {
        TeamRecentMatch leg = new TeamRecentMatch(KICKOFF.minusDays(7), "UEFA Europa League", "L", 0, "Fenerbahce", false, 1, 2, null, null);
        List<TeamForm> forms = List.of(
            new TeamForm("Galatasaray", null, null, null, null, null, null, null, null, null, leg, 38, 15, 0, 21, "Promotion - Champions League",
                null),
            new TeamForm("Fenerbahce", null, null, null, null, null, null, null, null, null, null, 12, 15, 26, -2, null, null));

        List<String> lines = lines(ForecastPrompt.buildUser(match("UEFA Europa League", "Round of 16"), forms, List.of()));

        assertThat(lines).contains("Turnuva aşaması: Round of 16.",
            "Önceki karşılaşma (aynı turnuva, ilk maç, 7 gün önce): Fenerbahce 2-1 Galatasaray.",
            "Puan durumu ve hedefler (API-Football):",
            "- Galatasaray: 15 maçta 38 puan; lider; küme düşme bölgesinin 21 puan üstünde; tablodaki bölge: Promotion - Champions League.",
            "- Fenerbahce: 15 maçta 12 puan; lidere 26 puan geride; küme düşme bölgesinde, güvenli sıranın 2 puan gerisinde.");
    }

    @Test
    void restDaysAndNextMatch() {
        LocalDate day = KICKOFF.toLocalDate();
        TeamNextMatch next = new TeamNextMatch(KICKOFF.plusDays(3), "Süper Lig ", 9, "Trabzonspor", false);
        List<TeamForm> forms = List.of(
            new TeamForm("Galatasaray", null, null, null, null, null, day.minusDays(3), "UEFA Avrupa Ligi", null, null, null, null, null, null, null,
                null, next),
            new TeamForm("Fenerbahce", "WWDLW", null, null, null, null, day.minusDays(7), null, null, null, null, null, null, null, null, null, null));

        List<String> lines = lines(ForecastPrompt.buildUser(match("Süper Lig", null), forms, List.of()));

        assertThat(lines).contains("Dinlenme (son resmi maçtan bu maça): Galatasaray 3 gün (önceki maç: UEFA Avrupa Ligi); Fenerbahce 7 gün.",
            "Sonraki maç (bu maçtan sonra): Galatasaray 3 gün sonra Süper Lig, rakip Trabzonspor (deplasman).");
        // Yalnızca dinlenme bilgisi olan takım form bölümüne girmez.
        int formStart = lines.indexOf("Form (bu sezon, API-Football):");
        assertThat(lines.get(formStart + 1)).isEqualTo("- Fenerbahce: son 5 maç (en yeni önce) G G B M G.");
        assertThat(lines.get(formStart + 2)).isEmpty();
    }

    @Test
    void officialLineups() {
        List<LineupPlayer> players = List.of(new LineupPlayer("Muslera", 1, "Goalkeeper", 1, null), new LineupPlayer("Icardi", 9, "Attacker", 2, null));
        TeamLineup lineup = new TeamLineup("Fenerbahce", "4-2-3-1", players, TeamLineup.OFFICIAL, null);

        List<String> lines = lines(ForecastPrompt.buildUser(match("Süper Lig", null), List.of(), List.of(lineup)));

        assertThat(lines).containsSequence("İlk 11:", "- Fenerbahce (resmi, 4-2-3-1): Muslera, Icardi");
    }

    @Test
    void absencesRefereeAndProbableLineupsFromReport() {
        RefereeInfo referee = new RefereeInfo("Halil Umut Meler", 12, 4.8, 0.2, 0.3, null, new LocalizedText("Sert müdahaleye hızlı kart gösterir.", "x"),
            "Balanced", null, null, null, null, null);
        List<TeamAbsence> players = List.of(
            new TeamAbsence("Fenerbahce", "Edin Dzeko", "Injured", new LocalizedText("Diz sakatlığı", "Knee injury"), null, "Attacker", 9, null),
            new TeamAbsence("Fenerbahce", "Fred", "Doubtful", new LocalizedText("", ""), null, null, null, null));
        TeamLineup probable = new TeamLineup("Galatasaray", null, List.of(new LineupPlayer("Muslera", null, null, null, null)), TeamLineup.PROBABLE,
            null);
        AbsenceReport report = new AbsenceReport(AbsenceReport.READY, players, List.of(), null, referee, null, List.of(probable), null, null);

        List<String> lines = lines(ForecastPrompt.buildUser(match("Süper Lig", null), List.of(), List.of(), report, ForecastPrompt.Context.EMPTY));

        assertThat(lines).containsSequence(
            "Hakem: Halil Umut Meler — maç başına 4,8 sarı, 0,2 kırmızı, 0,3 penaltı (12 maç). Tarz: Sert müdahaleye hızlı kart gösterir.",
            "",
            "Eksik oyuncular (maç günü resmi açıklamalar):",
            "- Galatasaray: açıklanan eksik yok",
            "- Fenerbahce: Edin Dzeko (forvet, sakat, Diz sakatlığı); Fred (şüpheli)",
            "İlk 11:",
            "- Galatasaray (muhtemel): Muslera");
    }

    @Test
    void absenceStatesAndNameOnlyReferee() {
        RefereeInfo nameOnly = new RefereeInfo("Halil Umut Meler", null, null, null, null, null, null, null, null, null, null, null, null);
        AbsenceReport preliminary = new AbsenceReport(AbsenceReport.PRELIMINARY, List.of(), List.of(), null, nameOnly, null, null, null, null);

        List<String> lines = lines(ForecastPrompt.buildUser(match("Süper Lig", null), List.of(), List.of(), preliminary, ForecastPrompt.Context.EMPTY));

        assertThat(lines).contains("Eksik oyuncular (ön bilgi: şu ana kadar açıklananlar; maç günü kesinleşir):").noneMatch(l -> l.startsWith("Hakem"));
        assertThat(lines(ForecastPrompt.buildUser(match("Süper Lig", null), List.of(), List.of(), AbsenceReport.pending(),
            ForecastPrompt.Context.EMPTY)))
            .contains("Eksik oyuncular: henüz netleşmedi (maç günü açıklanır).");
    }

    @Test
    void systemPromptIsV1Text() {
        assertThat(ForecastPrompt.SYSTEM).startsWith("Sen deneyimli bir futbol analistisin.").endsWith("}").contains("\"penalties\": { \"expected\": 0.3");
    }
}
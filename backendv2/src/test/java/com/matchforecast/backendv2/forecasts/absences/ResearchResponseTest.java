package com.matchforecast.backendv2.forecasts.absences;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.List;
import java.util.Map;
import java.util.stream.Collectors;
import java.util.stream.IntStream;

import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.RefereeInfo;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.json.JsonMapper;

/**
 * Araştırma cevabının okunması (v1'deki GeminiAbsenceResearcherTests örnekleri).
 */
class ResearchResponseTest {

    private static final String MELER = "Halil Umut Meler";
    private static final MatchSummary MATCH = new MatchSummary(5, OffsetDateTime.parse("2026-12-22T20:00:00+03:00"), "UEFA Europa Conference League", "Turkey", "CSKA Sofia", "Trabzonspor", "NS", null, null, null, null, null, null, null, null, null, null, null, null, 203, 2026, null);

    private static JsonNode json(String text) {
        return JsonMapper.builder().build().readTree(text);
    }

    @Test
    void refereeStatsAreReadAndImplausibleNumbersDropped() {
        RefereeInfo referee = ResearchResponse.referee(json("""
            { "name": "Halil Umut Meler", "matches": "12", "yellowPerMatch": 5.3, "redPerMatch": 0.2, "penaltiesPerMatch": 0.3,
              "foulsPerMatch": 140, "style": "Kartı erken çıkarır.", "styleEn": "Books early.", "var": "Ali Şansalan", "avar": "A. Şansalan", "country": "Turkey" }
            """), null);

        assertThat(referee).isEqualTo(new RefereeInfo(MELER, 12, 5.3, 0.2, 0.3, null, LocalizedText.of("Kartı erken çıkarır.", "Books early."), "Strict",
            "Ali Şansalan", null, null, null, "tr"));
    }

    @Test
    void officialRefereeNameWinsAndAnotherPersonsStatsAreDropped() {
        RefereeInfo same = ResearchResponse.referee(json("{ \"name\": \"H. U. Meler\", \"yellowPerMatch\": 4.0, \"var\": \"H. U. Meler\", \"avar\": \"Hakem 2\" }"), MELER);
        RefereeInfo other = ResearchResponse.referee(json("{ \"name\": \"Cüneyt Çakır\", \"yellowPerMatch\": 4.0, \"var\": \"Ali Şansalan\" }"), MELER);

        assertThat(same.name()).isEqualTo(MELER);
        assertThat(same.strictness()).isEqualTo("Balanced");
        assertThat(same.var()).isNull();
        assertThat(same.avar()).isNull();
        assertThat(other).isEqualTo(new RefereeInfo(MELER, null, null, null, null, null, null, null, null, null, null, null, null));
        assertThat(ResearchResponse.referee(json("null"), MELER).name()).isEqualTo(MELER);
        assertThat(ResearchResponse.referee(json("null"), null)).isNull();
        assertThat(ResearchResponse.referee(json("{}").path("referee"), null)).isNull();
    }

    @Test
    void formKeepsOnlyRecentResultsAndPlausibleLastMatch() {
        List<TeamForm> form = ResearchResponse.form(json("""
            [ { "team": "Trabzonspor A.Ş.", "last5": "G, G, B, M, G", "leaguePosition": 3, "lastMatchDate": "2026-12-22", "lastMatchCompetition": "Süper Lig" },
              { "team": "CSKA Sofia", "lastMatchDate": "2026-12-19", "lastMatchCompetition": "Bulgarian Cup" },
              { "team": "Başka Takım", "last5": "WWWWW" } ]
            """), MATCH);

        assertThat(form).extracting(TeamForm::team).containsExactly("CSKA Sofia", "Trabzonspor");
        assertThat(form.get(0).lastMatchDate()).isEqualTo(LocalDate.of(2026, 12, 19));
        assertThat(form.get(0).lastMatchCompetition()).isEqualTo("Bulgarian Cup");
        assertThat(form.get(1).last5()).isEqualTo("WWDLW");
        assertThat(form.get(1).leaguePosition()).isNull();
        assertThat(form.get(1).lastMatchDate()).isNull();
        assertThat(form.get(1).lastMatchCompetition()).isNull();
        assertThat(ResearchResponse.form(json("""
            [ { "team": "Trabzonspor", "last5": "WWXLW", "lastMatchDate": "26.11.2026" }, { "team": "CSKA Sofia", "last5": "WWDLWDL", "lastMatchDate": "2026-11-21" } ]
            """), MATCH)).isEmpty();
        assertThat(ResearchResponse.form(json("null"), MATCH)).isEmpty();
    }

    @Test
    void lineupsNeedElevenDifferentAvailablePlayers() {
        String names = IntStream.rangeClosed(1, 11).mapToObj(i -> "\"Oyuncu" + (char) ('A' + i) + "\"").collect(Collectors.joining(","));
        JsonNode raw = json("[ { \"team\": \"Trabzonspor\", \"formation\": \"4-2-3-1\", \"players\": [" + names + "] },"
            + " { \"team\": \"CSKA Sofia\", \"players\": [\"Tek\"] } ]");
        Map<String, List<LineupPlayer>> squads = Map.of("Trabzonspor", List.of(new LineupPlayer("OyuncuB", 7, "Goalkeeper", 70, "b.png")));

        List<TeamLineup> lineups = ResearchResponse.lineups(raw, MATCH, squads, List.of());

        assertThat(lineups).singleElement().satisfies(lineup -> {
            assertThat(lineup.formation()).isEqualTo("4-2-3-1");
            assertThat(lineup.kind()).isEqualTo(TeamLineup.PROBABLE);
            assertThat(lineup.players()).hasSize(11).contains(new LineupPlayer("OyuncuB", 7, "Goalkeeper", 70, "b.png"));
        });
        TeamAbsence injured = new TeamAbsence("Trabzonspor", "OyuncuC", TeamAbsence.INJURED, LocalizedText.EMPTY, null, null, null, null);
        assertThat(ResearchResponse.lineups(raw, MATCH, squads, List.of(injured))).isEmpty();
        assertThat(ResearchResponse.lineups(raw, MATCH, squads, List.of(injured.with(TeamAbsence.DOUBTFUL, LocalizedText.EMPTY)))).hasSize(1);
    }

    @ParameterizedTest
    @CsvSource(value = {"4-2-3-1|4-2-3-1", "' 4-4-2 '|4-4-2", "4-4-3|null", "10|null", "4-0-6|null", "x|null"}, delimiter = '|', nullValues = "null")
    void formationsMustAddUpToTen(String raw, String expected) {
        assertThat(ResearchResponse.formation(raw)).isEqualTo(expected);
    }

    @ParameterizedTest
    @CsvSource(value = {"\"beIN Sports\"|beIN SPORTS", "\"TRT Spor ve Bein Sports Max 1\"|TRT Spor, beIN SPORTS MAX 1", "\"Bilinmiyor\"|-", "\"\"|-", "null|-", "42|-",
        "[\"beIN SPORTS 1\", \"beIN SPORTS 1 HD\"]|beIN SPORTS 1", "{ \"tr\": \"TRT Spor\" }|TRT Spor",
        "\"Bu maçın yayıncısı henüz açıklanmadı ancak beIN Sports olması bekleniyor\"|-"}, delimiter = '|', quoteCharacter = '\0', nullValues = "-")
    void broadcasterIsAShortChannelName(String raw, String expected) {
        assertThat(ResearchResponse.broadcaster(json(raw))).isEqualTo(expected);
    }

    @ParameterizedTest
    @CsvSource(value = {"80|80", "\"72\"|72", "140|100", "-3|0", "\"yüksek\"|-", "null|-"}, delimiter = '|', quoteCharacter = '\0', nullValues = "-")
    void interestIsClampedToHundred(String raw, Integer expected) {
        assertThat(ResearchResponse.interest(json(raw))).isEqualTo(expected);
    }
}

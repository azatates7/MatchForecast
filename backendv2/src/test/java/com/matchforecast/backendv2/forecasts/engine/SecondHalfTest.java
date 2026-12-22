package com.matchforecast.backendv2.forecasts.engine;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;

import java.math.BigDecimal;
import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.ForecastSamples;
import com.matchforecast.backendv2.forecasts.engine.SecondHalfBuilder.AiResponse;
import com.matchforecast.backendv2.matches.MatchDetails.EventTypes;
import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import com.matchforecast.backendv2.models.common.forecast.SecondHalfForecast;
import com.matchforecast.backendv2.models.common.match.MatchEvent;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;

/**
 * İkinci yarı analizinin hesabı ve prompt'u (v1'deki SecondHalfTests ile aynı örnekler).
 */
class SecondHalfTest {

    private static final ForecastProperties OPTIONS = EngineSamples.options(10, 55, 98);
    private static final OffsetDateTime NOW = OffsetDateTime.parse("2026-12-02T21:50:00+03:00");

    private static AiResponse ai(double home, double away, double corners, double cards) {
        return new AiResponse(home, away, corners, cards, "Ev sahibi baskılı.", "Hosts pressing.");
    }

    @Test
    void buildAddsHalftimeScoreToFinalOutcome() {
        // 1-0 önde ev sahibi, ikinci yarı beklentileri eşit: maç sonunda ev sahibi açık favori, beraberlik ikinci.
        SecondHalfForecast r = SecondHalfBuilder.build(ai(0.7, 0.7, 4.6, 2.2), 1, 0, null, OPTIONS, NOW);

        assertThat(r.finalHome() + r.finalDraw() + r.finalAway()).isBetween(99, 101);
        assertThat(r.finalHome()).isGreaterThan(r.finalDraw());
        assertThat(r.finalDraw()).isGreaterThan(r.finalAway());
        assertThat(r.likelyFinalScores()).hasSize(3).allSatisfy(score -> assertThat(score.home()).isGreaterThanOrEqualTo(1));
        assertThat(r.halftimeHome()).isEqualTo(1);
        assertThat(r.halftimeAway()).isZero();
        assertThat(r.generatedAt()).isEqualTo(NOW);
        assertThat(r.summary().tr()).isEqualTo("Ev sahibi baskılı.");
    }

    @Test
    void buildSplitsNextGoalByExpectations() {
        SecondHalfForecast r = SecondHalfBuilder.build(ai(1.2, 0.4, 4.6, 2.2), 0, 0, null, OPTIONS, NOW);

        assertThat(r.nextGoalHome() + r.nextGoalAway() + r.noMoreGoals()).isBetween(99, 101);
        // 1.2 / 0.4 = 3 kat
        assertThat(r.nextGoalHome()).isGreaterThan(2 * r.nextGoalAway());
        // "Başka gol yok" = ikinci yarıda gol olmaması
        assertThat(r.noMoreGoals() + r.goalYes()).isBetween(99, 101);
        assertThat(r.goalYes()).isGreaterThan(r.over15());
    }

    @Test
    void buildUsesHalfLinesForCornersAndCardsAndClampsExtremes() {
        SecondHalfForecast r = SecondHalfBuilder.build(ai(9, -1, 4.6, 0.1), 2, 2, null, OPTIONS, NOW);

        assertThat(r.cornersLine()).isEqualByComparingTo("4.5");
        assertThat(r.yellowCardsLine()).isEqualByComparingTo("0.5");
        assertThat(r.cornersOver()).isBetween(40, 70);
        assertThat(r.expectedHomeGoals()).isEqualTo(OPTIONS.maxTeamGoals() / 2);
        assertThat(r.expectedAwayGoals()).isEqualTo(0.05);
    }

    @ParameterizedTest
    @CsvSource({"4.6,4.5", "4.1,4.5", "0.3,0.5", "2.0,2.5"})
    void lineIsHalfAboveWholePart(double expected, BigDecimal line) {
        assertThat(SecondHalfBuilder.line(expected)).isEqualByComparingTo(line);
    }

    @Test
    void parseReadsJsonInsideTextAndRejectsMissingGoals() {
        AiResponse parsed = SecondHalfBuilder.parse(
            "Tamam: ```json {\"homeGoals\": 0.9, \"awayGoals\": 0.5, \"corners\": 4.2, \"yellowCards\": 2, \"summary\": \"a\", \"summaryEn\": \"b\"} ```");

        assertThat(List.of(parsed.homeGoals(), parsed.awayGoals(), parsed.corners(), parsed.yellowCards())).containsExactly(0.9, 0.5, 4.2, 2.0);
        assertThatThrownBy(() -> SecondHalfBuilder.parse("{\"corners\": 4}")).isInstanceOf(IllegalArgumentException.class);
        assertThatThrownBy(() -> SecondHalfBuilder.parse("yok")).isInstanceOf(IllegalArgumentException.class);
    }

    @Test
    void promptListsFirstHalfSubstitutionsWithKeyPlayerNote() {
        MatchSummary match = new MatchSummary(1, NOW, "Süper Lig", "Turkey", "Çorum FK", "Amed SK", "HT", null, null, null, null, null, 1, 2,
            null, null, null, null, null, null, null, null);
        ForecastResult baseline = ForecastSamples.read("""
            {"outcomes":{"home":40,"draw":30,"away":30},
             "stats":[{"metric":"HomeGoals","expected":1.456},{"metric":"Penalties","expected":0.2}],
             "absences":{"form":[{"team":"Amed SK",
              "keyPlayers":[{"playerId":10,"name":"D. Saba","starts":14,"teamMatches":16,"goals":6,"assists":2}]}]}}
            """);
        List<MatchEvent> events = List.of(
            new MatchEvent(30, null, "away", EventTypes.SUBSTITUTION, "Furkan Soyalp", 11, "D. Saba", 10, null, null),
            new MatchEvent(40, null, "home", EventTypes.YELLOW_CARD, "Umut", 20, null, null, null, null),
            new MatchEvent(60, null, "home", EventTypes.GOAL, "Umut", 20, null, null, null, "1-0"));

        String prompt = SecondHalfPrompt.buildUser(match, baseline, null, events);

        assertThat(prompt)
            .contains("- HomeGoals: 1.46\n")
            .doesNotContain("Penalties")
            .contains("- Maç sonucu olasılıkları: ev %40, beraberlik %30, deplasman %30")
            .contains("İlk yarı istatistikleri alınamadı")
            .contains("- 30' Amed SK: oyuncu değişikliği (D. Saba => Furkan Soyalp)\n")
            .contains("- 40' Çorum FK: sarı kart (Umut)")
            .doesNotContain("60'")
            .contains("İlk yarıdaki oyuncu değişiklikleri")
            .contains("- Amed SK: 1 değişiklik")
            .contains("30': çıkan D. Saba, giren Furkan Soyalp, 45. dakikadan önce; çıkan kilit oyuncu: sezonda 14/16 maçta ilk 11, 6 gol, 2 asist")
            .doesNotContain("- Çorum FK:");
    }
}
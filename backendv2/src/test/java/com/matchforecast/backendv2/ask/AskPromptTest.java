package com.matchforecast.backendv2.ask;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.OffsetDateTime;
import java.util.List;

import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import tools.jackson.databind.json.JsonMapper;

/**
 * Sohbetin saf parçaları: istem metni, takım adı eşleştirme ve hazır cevaplar (v1'deki AskTests).
 */
class AskPromptTest {

    private static final OffsetDateTime NOW = OffsetDateTime.parse("2026-12-22T12:00:00+03:00");

    private static AskForecast forecast(String json) {
        return JsonMapper.builder().build().readValue(json, AskForecast.class);
    }

    @Test
    void describesAForecastLikeV1() {
        AskForecast forecast = forecast("""
            {"match":{"id":7,"kickoff":"2026-12-23T20:30:00+03:00","league":"Süper Lig","country":"Turkey","homeTeam":"Trabzonspor","awayTeam":"Başakşehir","status":"NS"},
             "summary":{"tr":"Özet","en":"Summary"},
             "outcomes":{"home":50,"draw":27,"away":23,"bttsYes":55,"firstHalfHome":40,"firstHalfDraw":42,"firstHalfAway":18,"likelyScores":[{"home":2,"away":1,"percent":9}]},
             "stats":[{"metric":"HomeGoals","label":{"tr":"Gol","en":"Goals"},"expected":1.650},{"metric":"Corners","expected":10.0},{"metric":"RedCards","expected":0.125}],
             "predictions":[{"rank":1,"label":{"tr":"2.5 Üst","en":"Over 2.5"},"confidence":58}],
             "absences":{"state":"Ready","players":[{"team":"Trabzonspor","player":"Okan Kaya","reason":{"tr":"Sakat","en":"Injured"}}],
              "form":[{"team":"Başakşehir","last5":"WDL","leaguePosition":4},{"team":"Trabzonspor"}],"referee":{"name":"Halil Umut Meler","country":"tr"}},
             "lineups":[{"team":"Trabzonspor","kind":"Official","players":[{"name":"Uğurcan"},{"name":"Onana"}]},{"team":"Başakşehir","kind":"Probable","players":[{"name":"Volkan"}]}],
             "lineupsAfterForecast":true}
            """);

        assertThat(AskPrompt.describe(forecast, NOW)).isEqualTo("""
            MAÇ: Trabzonspor – Başakşehir, Süper Lig, 23 Aralık 2026 Çarşamba günü (Yarın) saat 20:30.
            Maç sonucu olasılıkları: Trabzonspor %50, beraberlik %27, Başakşehir %23. Karşılıklı gol %55.
            İlk yarı: Trabzonspor %40, beraberlik %42, Başakşehir %18.
            En olası skorlar: 2-1 (%9).
            Beklentiler: HomeGoals 1,65, Corners 10, RedCards 0,13.
            Öne çıkan tahminler: 2.5 Üst %58.
            Yorum: Özet
            Trabzonspor eksikleri: Okan Kaya (Sakat).
            Trabzonspor formu: son maçlar bilinmiyor (en yeni önce, W galibiyet, D beraberlik, L mağlubiyet).
            Trabzonspor resmi ilk 11: Uğurcan, Onana.
            Başakşehir formu: son maçlar WDL (en yeni önce, W galibiyet, D beraberlik, L mağlubiyet), lig sırası 4.
            Hakem: Halil Umut Meler.
            Not: resmi ilk 11 tahminden sonra açıklandı; tahmin henüz bu kadroyla yenilenmedi.
            """);
        assertThat(AskPrompt.describeShort(forecast, NOW)).isEqualTo(
            "- Trabzonspor – Başakşehir, Süper Lig, 23 Aralık 2026 Çarşamba günü (Yarın) saat 20:30: 1 %50, X %27, 2 %23; en güçlü tahmin 2.5 Üst %58\n");
        assertThat(AskPrompt.describePast(forecast, 2, null, NOW)).contains(": sonuç bilinmiyor; tahmin 1 %50");
    }

    @Test
    void liveMatchShowsScoreAndMinute() {
        AskForecast forecast = forecast("""
            {"match":{"id":7,"kickoff":"2026-12-22T11:00:00+03:00","league":"Lig","country":"X","homeTeam":"A","awayTeam":"B","status":"1H","elapsed":40,"homeGoals":1,"awayGoals":0}}
            """);

        assertThat(AskPrompt.describeWithoutForecast(forecast.match(), NOW))
            .isEqualTo("MAÇ: A – B, Lig, 22 Aralık 2026 Salı günü saat 11:00. Skor 1-0 (canlı, 40. dakika).\nTahmini yok.\n");
    }

    @Test
    void userPromptContainsLanguageDayRecordsAndQuestion() {
        assertThat(AskPrompt.buildUser(" Kim kazanır ? ", "KAYIT\n\n", NOW)).isEqualTo("""
            CEVAP DİLİ: Türkçe
            BUGÜN: 22 Aralık 2026 Salı

            KAYITLAR:
            KAYIT

            SORU:
            Kim kazanır ?""");
        assertThat(AskPrompt.SYSTEM).startsWith("Sen bir futbol maç analizi sitesinin yardımcısısın.").endsWith("{\"answer\": \"cevap metni\"}");
    }

    @ParameterizedTest
    @CsvSource({
        "1, 23 Aralık 2026 Çarşamba günü (Yarın) saat 20:30",
        "0, 22 Aralık 2026 Salı günü saat 20:30",
        "2, 24 Aralık 2026 Perşembe günü saat 20:30"
    })
    void dateTextMarksTomorrow(int days, String expected) {
        // İstanbul'da 22 Aralık 00:30, UTC'de hâlâ 21 Aralık.
        OffsetDateTime now = OffsetDateTime.parse("2026-12-21T21:30:00Z");

        assertThat(AskPrompt.dateText(OffsetDateTime.parse("2026-12-22T17:30:00Z").plusDays(days), now)).isEqualTo(expected);
    }

    @ParameterizedTest
    @CsvSource(delimiter = '|', quoteCharacter = '`', value = {
        "{\"answer\":\" Evet. \"} | Evet.",
        "```````json {\"answer\":\"Evet.\"} ``````` | Evet.",
        "Evet. | Evet.",
        "{\"answer\": \"yarım |",
        "{\"answer\":\"\"} |"
    })
    void answerIsReadFromJsonOrPlainText(String raw, String expected) {
        assertThat(AskPrompt.parseAnswer(raw)).isEqualTo(expected);
    }

    @ParameterizedTest
    @CsvSource({"Trabzonspor'un maçı, 1", "trabzon basaksehir, 2.1", "TRABZONSPOR BAŞAKŞEHİR ne olur, 2", "Kim kazanır ?, 0"})
    void scoreCountsMentionedTeams(String question, double expected) {
        assertThat(TeamMentions.score(TeamMentions.tokens(question), "Trabzonspor", "Başakşehir")).isEqualTo(expected);
    }

    @Test
    void scorePrefersTheExactClubAndIgnoresEverydayWords() {
        List<String> question = TeamMentions.tokens("Manchester City maçını kim kazanır ?");

        assertThat(TeamMentions.score(question, "Manchester City", "Fulham")).isGreaterThan(TeamMentions.score(question, "Manchester United", "Everton"));
        assertThat(TeamMentions.score(question, "Rubin Kazan", "Leicester City")).isZero();
    }

    // "Trabzonspor" sorusuna 1461 Trabzon FK karışmaz; yalnızca "Trabzon" yazılırsa Trabzonspor öndedir.
    @Test
    void trabzonsporIsNotMixedWith1461Trabzon() {
        for (String question : List.of("Trabzonspor un maçı ne zaman", "Trabzonspor'un maçı", "Trabzonsporun maçı")) {
            assertThat(score(question, "Trabzonspor")).isEqualTo(1);
            assertThat(score(question, "1461 Trabzon FK")).isZero();
        }

        assertThat(score("Trabzon maçı", "Trabzonspor")).isGreaterThan(score("Trabzon maçı", "1461 Trabzon FK"));
        assertThat(score("1461 Trabzon maçı", "1461 Trabzon FK")).isGreaterThan(score("1461 Trabzon maçı", "Trabzonspor"));
    }

    // Altyapı, ikinci takım ve kadın takımı yalnızca soruda yazılırsa.
    @ParameterizedTest
    @CsvSource({
        "Fenerbahçe nin bir sonraki maçı ne zaman, Fenerbahce U19, 0",
        "Fenerbahçe U19 maçı ne zaman ?, Fenerbahce U19, 1.25",
        "Fenerbahçe U-19 maçı, Fenerbahce U19, 1.25",
        "Fenerbahçe 19 yaş altı maçı, Fenerbahce U19, 1.25",
        "Fenerbahçe U19 maçı, Fenerbahce U21, 0",
        "Arsenal maçı, Arsenal W, 0",
        "Arsenal kadın takımı, Arsenal W, 1.25",
        "Barcelona maçı, Barcelona B, 0",
        "Fenerbahçe maçı, Fenerbahçe, 1"
    })
    void otherSquadsMatchOnlyWhenAsked(String question, String team, double expected) {
        assertThat(score(question, team)).isEqualTo(expected);
    }

    private static double score(String question, String team) {
        return TeamMentions.score(TeamMentions.tokens(question), team, "Alanyaspor");
    }

    @ParameterizedTest
    @CsvSource(delimiter = '|', value = {
        "SELAMMM! | Merhaba,",
        "Merhaba, nasılsın ? | İyiyim,",
        "İyiyim, teşekkürler | Sevindim,",
        "çok teşekkür ederim | Rica ederim,",
        "Tamam, sağ ol | Rica ederim,",
        "thanks | Rica ederim,",
        "Merhaba, Trabzonspor maçı ne olur ? |",
        "Trabzonspor nasıl ? |",
        "how ? |",
        "tamam |",
        "?! |"
    })
    void smallTalkRepliesOnlyWhenNothingElseIsAsked(String message, String start) {
        String reply = SmallTalk.reply(message);

        if (start == null) {
            assertThat(reply).isNull();
        } else {
            assertThat(reply).startsWith(start);
        }
    }
}

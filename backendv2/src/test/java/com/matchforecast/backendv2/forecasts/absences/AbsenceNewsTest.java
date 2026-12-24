package com.matchforecast.backendv2.forecasts.absences;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.Mockito.doAnswer;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.when;

import java.net.URI;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Queue;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ConcurrentLinkedQueue;
import java.util.stream.Collectors;
import java.util.stream.Stream;

import com.matchforecast.backendv2.forecasts.absences.PublishedScoreChecker.Response;
import com.matchforecast.backendv2.forecasts.absences.PublishedScores.Article;
import com.matchforecast.backendv2.models.common.forecast.AbsenceSource;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.Arguments;
import org.junit.jupiter.params.provider.MethodSource;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.data.redis.core.ValueOperations;
import tools.jackson.databind.json.JsonMapper;

/**
 * Maç önü haberlerinden eksik oyuncular; örnekler v1'deki AbsenceNewsTests ile aynı.
 */
class AbsenceNewsTest {

    private static final String LIST = "https://www.haber.example/sitemap/news.xml";
    private static final String PREVIEW = "https://www.haber.example/spor/besiktas-eskisehirspor-muhtemel-11-ler-1";
    private static final MatchSummary MATCH = new MatchSummary(1, OffsetDateTime.parse("2026-12-24T20:30:00+03:00"), "Türkiye Kupası", "Turkey", "Beşiktaş", "Eskişehirspor",
        "NS", null, null, null, null, null, 1, 2, null, null, null, null, null, 206, 2026, null);

    private final Map<String, String> store = new ConcurrentHashMap<>();
    private final Queue<String> asked = new ConcurrentLinkedQueue<>();

    private static LineupPlayer player(int id, String name) {
        return new LineupPlayer(name, null, null, id, null);
    }

    private static Map<String, List<LineupPlayer>> squads() {
        Map<String, List<LineupPlayer>> squads = new LinkedHashMap<>();
        squads.put("Beşiktaş", List.of(player(1, "L. Trossard"), player(2, "E. Agbadou"), player(3, "T. Bulut"), player(4, "M. Rashica"), player(5, "Ersin Destanoğlu"),
            player(6, "Talisca"), player(7, "A. Yılmaz")));
        squads.put("Eskişehirspor", List.of(player(20, "A. Dereli"), player(21, "B. Yılmaz"), player(22, "A. Yıldırım")));

        return squads;
    }

    private static String page(String body) {
        return "<html><head><title>Beşiktaş - Eskişehirspor muhtemel 11'ler</title><meta property=\"article:published_time\" content=\"2026-12-23T10:00:00+03:00\">"
            + "<meta property=\"og:site_name\" content=\"Haber\"></head><body><p>" + body + "</p></body></html>";
    }

    static Stream<Arguments> sentences() {
        return Stream.of(
            Arguments.of("Siyah-beyazlılarda sakatlıkları süren Leandro Trossard ve Emmanuel Agbadou, Eskişehirspor maçında da formasından uzak kalacak.",
                "1 Injured, 2 Injured"),
            Arguments.of("Siyah-beyazlı takımda Trossard ve Agbadou, sakatlıkları sebebiyle mücadelede görev alamayacak.",
                "1 Injured, 2 Injured"),
            Arguments.of("Sakatlıkları süren <strong>Leandro Trossard</strong> ve Emmanuel Agbadou takımdaki yerlerini alamayacak.",
                "1 Injured, 2 Injured"),
            Arguments.of("Belçikalı Trossard'dan yararlanamayacak Italiano'nun planı hazır. Beşiktaş, Agbadou'dan yararlanamayacak.",
                "2 NotInSquad"),
            Arguments.of("Sakatlığı süren Trossard 'nun yanı sıra kart cezalısı Agbadou ile izinli Rashica karşılaşmada forma giyemeyecek.",
                "1 Injured, 2 Suspended, 4 NotInSquad"),
            Arguments.of("Bademcik iltihabı geçiren Talisca maçta forma giyemiyor.",
                "6 Injured"),
            Arguments.of("Sakatlar: Agbadou, Trossard, Taylan Bulut (Şüpheli) Cezalılar: Mehmet Rashica</p><p>Sakatlar: Ahmet Dereli</p><p>Cezalılar: Yok",
                "2 Injured, 1 Injured, 3 Doubtful, 4 Suspended, 20 Injured"),
            Arguments.of("Beşiktaş'ta eksikler:</p><p>L. Trossard, Milot Rashica",
                "1 NotInSquad, 4 NotInSquad"),
            Arguments.of("Sakatlığı süren Burak Yılmaz forma giyemeyecek.",
                "21 Injured"),
            Arguments.of("Sakatlığı süren Yılmaz forma giyemeyecek.",
                ""),
            Arguments.of("Sakatlığı süren Orkun Trossard forma giyemeyecek.",
                ""),
            Arguments.of("Sakatlığını atlatan Trossard kadroda yer alacak.",
                ""),
            Arguments.of("Trossard'ın forma giyemeyeceği maçta Rashica ilk 11'de başlayacak.",
                ""),
            Arguments.of("Trossard'ın yerine Rashica oynayacak, Trossard'ın sakatlığı sürüyor.",
                ""),
            Arguments.of("Sakatlığı süren Trossard'ın sahada olması beklenmiyor.",
                ""),
            Arguments.of("Cezalı Trossard, Göztepe karşısında görev alamayacak.",
                ""),
            Arguments.of("Rashica ilk 11'de başlarken sakat Trossard forma giyemeyecek.",
                "1 Injured"),
            Arguments.of("Sakat Trossard forma giyemeyecek, Rashica ilk 11'de başlayacak.",
                "1 Injured"),
            Arguments.of("Trossard, sakatlığı nedeniyle son iki maçta forma giyemedi.",
                ""));
    }

    @ParameterizedTest
    @MethodSource("sentences")
    void readsOnlyClearAbsences(String body, String expected) {
        Article article = new Article(PREVIEW, PREVIEW, "Haber", "2026-12-23", "besiktas eskisehirspor", AbsenceNews.text(page(body)));

        assertThat(AbsenceNews.report(List.of(article), MATCH, squads()).players().stream().map(p -> p.playerId() + " " + p.status()).collect(Collectors.joining(", ")))
            .isEqualTo(expected);
    }

    private AbsenceNews news(String addresses) {
        StringRedisTemplate redis = mock(StringRedisTemplate.class);
        @SuppressWarnings("unchecked")
        ValueOperations<String, String> values = mock(ValueOperations.class);
        when(redis.opsForValue()).thenReturn(values);
        when(values.get(any())).thenAnswer(call -> store.get(call.<String>getArgument(0)));
        doAnswer(call -> store.put(call.getArgument(0), call.getArgument(1))).when(values).set(anyString(), anyString(), any(Duration.class));

        return new AbsenceNews(new PublishedScoreChecker(this::answer), redis, JsonMapper.builder().build(), "MatchForecast:", addresses);
    }

    private Response answer(URI address) {
        asked.add(address.toString());

        return new Response(200, Map.of(), LIST.equals(address.toString())
            ? "<urlset><url><loc>" + PREVIEW + "</loc></url><url><loc>https://www.haber.example/spor/besiktas-eskisehirspor-u19-maci</loc></url>"
                + "<url><loc>https://www.haber.example/spor/besiktas-goztepe-maci</loc></url><url><loc>https://www.haber.example/ekonomi/altin</loc></url></urlset>"
            : page("Sakatlığı süren Trossard forma giyemeyecek."));
    }

    @Test
    void opensOnlyThisMatchsNewsOnce() {
        AbsenceNews news = news(LIST);

        AbsenceNews.Report first = news.find(MATCH, squads());

        assertThat(first.players()).extracting(TeamAbsence::playerId).containsExactly(1);
        assertThat(first.sources()).containsExactly(new AbsenceSource("Haber", PREVIEW));
        assertThat(news.find(MATCH, squads())).isEqualTo(first);
        assertThat(asked).containsExactly(LIST, PREVIEW);
        // V1 aynı kayıtları okur.
        assertThat(store.get("MatchForecast:absence-news:v1:1")).contains("\"Url\":\"" + PREVIEW + "\"", "\"Text\":\"Sakatlığı süren");
        assertThat(store.get("MatchForecast:match-news:v1")).contains("\"Words\":\"spor besiktas eskisehirspor muhtemel");
        assertThat(news("").find(MATCH, Map.of())).isEqualTo(AbsenceNews.Report.EMPTY);
    }
}

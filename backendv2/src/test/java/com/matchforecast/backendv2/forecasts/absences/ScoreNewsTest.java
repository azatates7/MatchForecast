package com.matchforecast.backendv2.forecasts.absences;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.Mockito.doAnswer;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.when;

import java.net.URI;
import java.time.Clock;
import java.time.Duration;
import java.time.Instant;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.List;
import java.util.Map;
import java.util.Queue;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ConcurrentLinkedQueue;
import java.util.stream.Collectors;

import com.matchforecast.backendv2.forecasts.absences.PublishedScoreChecker.Response;
import com.matchforecast.backendv2.forecasts.absences.ScoreNews.Link;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.AiScore;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.data.redis.core.ValueOperations;
import tools.jackson.databind.json.JsonMapper;

/**
 * Haber sitelerinden yapay zeka skorları; örnekler v1'deki ScoreNewsTests ile aynı.
 */
class ScoreNewsTest {

    private static final String LIST = "https://www.haber.example/sitemap/news.xml";
    private static final String ARTICLE = "https://www.haber.example/spor/yapay-zeka-derbi-tahmini-1";
    private static final String TITLE = "Yapay zeka tahmin etti: Fenerbahçe - Trabzonspor";
    private static final OffsetDateTime KICKOFF = OffsetDateTime.parse("2026-12-13T20:00:00+03:00");
    private static final Clock CLOCK = Clock.fixed(Instant.parse("2026-12-13T09:00:00Z"), ZoneOffset.UTC);

    private final Map<String, String> store = new ConcurrentHashMap<>();
    private final Queue<String> asked = new ConcurrentLinkedQueue<>();

    private static MatchSummary match(String home, String away, OffsetDateTime kickoff) {
        return new MatchSummary(1, kickoff, "Süper Lig", "Turkey", home, away, "NS", null, null, null, null, null, 1, 2, null, null, null, null, null, 203, 2026, null);
    }

    private static MatchSummary match() {
        return match("Fenerbahçe", "Trabzonspor", KICKOFF);
    }

    private static String page(String body, String title) {
        return "<html><head><title>" + title + "</title><meta property=\"article:published_time\" content=\"2026-12-13T10:00:00+03:00\">"
            + "<meta property=\"og:site_name\" content=\"Haber\"></head><body>" + body + "</body></html>";
    }

    private static String scores(String body, String title, MatchSummary match) {
        return PublishedScores.scores(PublishedScores.article(page(body, title), URI.create(ARTICLE), ARTICLE), match).stream()
            .map(s -> s.provider() + " " + s.home() + "-" + s.away()).collect(Collectors.joining(", "));
    }

    @ParameterizedTest
    @CsvSource(delimiter = '|', quoteCharacter = '`', value = {
        "ChatGPT: Fenerbahçe 2-1 kazanır. Gemini: 2-2. Grok'un tahmini: Fenerbahçe ev sahibi avantajıyla kazanır: 3-1. Kumru: Fenerbahçe 0-3 Trabzonspor|GPT 2-1, Gemini 2-2, Grok 3-1, Kumru 0-3",
        // Kazanan başta yazılmışsa çevrilir.
        "Claude: Trabzonspor 2-1 kazanır|Claude 1-2",
        "ChatGPT: Trabzonspor 2-1 Fenerbahçe|GPT 1-2",
        // Adı "Cloud" yazılan Claude; yalnızca haberde Claude da geçiyorsa.
        "ChatGPT, Grok ve Claude'a sorduk. Grok: 1-1. Cloud: Karşılaşma 0-0 biter|Claude 0-0, Grok 1-1",
        "Cloud: Karşılaşma 0-0 biter|``",
        // İlk yarının ve geçmiş maçın skoru tahmin değildir.
        "ChatGPT: İlk yarı 1-0, maç sonucu Fenerbahçe 2-0 Trabzonspor|GPT 2-0",
        "Gemini, geçen hafta alınan 4-1'lik yenilgiyi hatırlatıyor. Gemini'nin tahmini: 1-1|Gemini 1-1",
        // Hangi takımın golü olduğu belli olmayan yazım alınmaz.
        "ChatGPT: sarı-lacivertliler 2-1 kazanır|``",
        "ChatGPT: Trabzonspor 1-2 kaybeder|``",
        "ChatGPT: Fenerbahçe karşısında bordo-mavililer 2-1 kazanır|``",
        "ChatGPT: 2-1. Grok: 1-1. ChatGPT: 3-0|Grok 1-1"})
    void readsScoresWithoutAClaim(String body, String expected) {
        assertThat(scores(body, TITLE, match())).isEqualTo(expected);
    }

    @Test
    void prefersTheScoreWithTeamNames() {
        assertThat(scores("Claude’un tahmini: 2-1. Claude’un skor tahmini: Gençlerbirliği 1-2 Galatasaray", "Yapay zeka Gençlerbirliği-Galatasaray maçı için tahminlerini yaptı",
            match("Gençlerbirliği", "Galatasaray", KICKOFF))).isEqualTo("Claude 1-2");
    }

    @Test
    void linksKeepOnlyFootballNewsAboutAi() {
        String sitemap = """
            <urlset><url><loc>https://a.example/teknoloji/yapay-zeka-calisanlari</loc><news:title>Yapay zeka çalışanları</news:title></url>
            <url><loc>https://a.example/haber/1</loc><news:title><![CDATA[ Yapay zekâ Süper Lig şampiyonunu açıkladı ]]></news:title></url>
            <url><loc>https://a.example/spor/derbi-2</loc><news:title>Derbinin hakemi belli oldu</news:title></url>
            <url><loc>https://a.example/spor/chatgpt-fenerbahce-trabzonspor-macini-tahmin-etti</loc></url></urlset>
            """;

        assertThat(ScoreNews.links(sitemap, URI.create(LIST))).containsExactly(new Link("https://a.example/haber/1", false),
            new Link("https://a.example/spor/chatgpt-fenerbahce-trabzonspor-macini-tahmin-etti", true));
        assertThat(ScoreNews.links("<a class=\"x\" href=\"/futbol/skor-3\" title=\"y\"><img src=\"z\"><b>Yapay zekadan</b> skor tahmini</a><a href=\"/futbol/4\">Maç sonucu</a>",
            URI.create("https://a.example/etiket"))).containsExactly(new Link("https://a.example/futbol/skor-3", true));
    }

    @Test
    void opensEachArticleOnceAndReadsSitesAtMostEveryHalfHour() {
        ScoreNews news = news(LIST);

        List<AiScore> first = news.find(match());

        assertThat(first).containsExactly(new AiScore("GPT", 2, 1, "Haber", ARTICLE));
        assertThat(news.find(match())).isEqualTo(first);
        assertThat(asked).containsExactly(LIST, ARTICLE);
        // V1 aynı kaydı okur.
        assertThat(store.get("MatchForecast:score-news:v1")).contains("\"Link\":\"" + ARTICLE + "\"", "\"Published\":\"2026-12-13\"", "\"Text\":\"chatgpt");

        store.remove("MatchForecast:score-news:checked");
        news.find(match());

        assertThat(asked).containsExactly(LIST, ARTICLE, LIST);
        assertThat(news.find(match("Beşiktaş", "Göztepe", KICKOFF))).isEmpty();
    }

    @ParameterizedTest
    @CsvSource({"'',0", LIST + ",9", LIST + ",-1"})
    void sitesAreNotReadWhenOffOrTheMatchIsNotNear(String addresses, int daysAhead) {
        assertThat(news(addresses).find(match("Fenerbahçe", "Trabzonspor", OffsetDateTime.now(CLOCK).plusDays(daysAhead).plusHours(1)))).isEmpty();
        assertThat(asked).isEmpty();
    }

    @Test
    void mergeKeepsTheKnownScoreAndTheCardOrder() {
        AiScore own = new AiScore("Gemini", 1, 0);
        AiScore gpt = new AiScore("GPT", 2, 1);
        AiScore kumru = new AiScore("Kumru", 0, 3);

        assertThat(ScoreNews.merge(List.of(own), List.of(kumru, new AiScore("Gemini", 2, 2), gpt))).containsExactly(gpt, own, kumru);
        assertThat(ScoreNews.merge(null, List.of())).isEmpty();
    }

    @SuppressWarnings("unchecked")
    private ScoreNews news(String addresses) {
        StringRedisTemplate redis = mock(StringRedisTemplate.class);
        ValueOperations<String, String> values = mock(ValueOperations.class);
        when(redis.opsForValue()).thenReturn(values);
        when(values.get(anyString())).thenAnswer(call -> store.get(call.<String>getArgument(0)));
        when(values.setIfAbsent(anyString(), anyString(), any(Duration.class)))
            .thenAnswer(call -> store.putIfAbsent(call.getArgument(0), call.getArgument(1)) == null);
        doAnswer(call -> store.put(call.getArgument(0), call.getArgument(1))).when(values).set(anyString(), anyString(), any(Duration.class));
        PublishedScoreChecker pages = new PublishedScoreChecker(address -> {
            asked.add(address.toString());

            return new Response(200, Map.of(), address.toString().equals(LIST)
                ? "<urlset><url><loc>" + ARTICLE + "</loc><news:title>Yapay zeka derbiyi tahmin etti</news:title></url></urlset>"
                : page("ChatGPT: Fenerbahçe 2-1 kazanır", TITLE));
        });

        return new ScoreNews(pages, redis, JsonMapper.builder().build(), CLOCK, "MatchForecast:", addresses);
    }
}

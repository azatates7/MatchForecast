package com.matchforecast.backendv2.forecasts.absences;

import java.net.URI;
import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.stream.Collectors;
import java.util.stream.Stream;

import com.matchforecast.backendv2.ask.TeamMentions;
import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.forecasts.absences.AbsenceNews.NewsLink;
import com.matchforecast.backendv2.forecasts.absences.PublishedScoreChecker.Page;
import com.matchforecast.backendv2.forecasts.absences.PublishedScores.Article;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.AiScore;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.stereotype.Component;
import org.springframework.web.util.HtmlUtils;
import tools.jackson.databind.json.JsonMapper;

/**
 * Haber sitelerindeki yapay zeka skorları (GPT, Gemini, Claude, Grok, Kumru); Google araması ve AI çağrısı yoktur. V1'deki ScoreNews ile aynı kurallar.
 * - Sitelerin haber listeleri (site haritası ya da "yapay zeka" etiketi) en sık REFRESH_INTERVAL'de bir, başlamamış bir maç açılırken okunur. Site haritaları son iki günü kapsar.
 * - Başlığında ya da adresinde yapay zeka ve futbol geçen yeni haberler bir kez açılır (bir okumada en çok MAX_ARTICLES); skor aranan kısmı saklanır. Kayıt v1 ile ortaktır.
 * - Haberin hangi maçın olduğuna ve yazan skora PublishedScores karar verir.
 * - Maçı açan kullanıcı en çok WAIT_SECONDS bekler; okuma arka planda sürer, sonucu bir sonraki açılışta görünür.
 * - Adresler ScoreNews__Pages (virgülle ayrılır); boşsa okunmaz. Fail-open: okunamayan site ötekileri etkilemez.
 */
@Component
public class ScoreNews {

    static final String DEFAULT_PAGES =
        "https://www.aspor.com.tr/sitemap/news.xml,https://www.fotomac.com.tr/sitemap/news.xml,https://www.sabah.com.tr/sitemap/news.xml,"
            + "https://www.takvim.com.tr/sitemap/news.xml,https://ajansspor.com/sitemap/news,https://www.sporx.com/sitemaps/GoogleNewsSitemap.php,"
            + "https://www.ntvspor.net/sitemaps/news-sitemap.xml,https://www.gzt.com/sitemap/news-sitemap,https://www.yenisafak.com/sitemap/news-sitemap,"
            + "https://www.sozcu.com.tr/feeds/sitemapgooglenews,https://www.haberturk.com/sitemap_google_news.xml,https://www.haberler.com/sitemap_google_news.xml,"
            + "https://www.haberler.com/spor_sitemap.xml,https://www.mynet.com/sitemaps/news/GoogleNews.xml,https://www.internethaber.com/googlenews.xml,"
            + "https://www.aksam.com.tr/xml/HaberSiteMap.xml,https://www.star.com.tr/sitemap-news.asp,https://www.turkiyegazetesi.com.tr/sitemap/google-news-sitemap,"
            + "https://www.yeniankara.com.tr/export/newsmap,https://www.cumhuriyet.com.tr/sitemaps/news.xml,https://www.fanatik.com.tr/haberleri/yapay-zeka,"
            + "https://www.milliyet.com.tr/haberleri/yapay-zeka,https://www.hurriyet.com.tr/haberleri/yapay-zeka,https://www.cnnturk.com/haberleri/yapay-zeka";

    private static final Log LOG = LogFactory.getLog(ScoreNews.class);
    private static final int MAX_ARTICLES = 12;
    private static final int MAX_STORED = 80;
    private static final int MAX_TEXT = 8000;
    private static final int KEEP_DAYS = 30;
    // Skor yazmayan ya da bundan eski haber yalnızca yeniden açılmasın diye saklanır.
    private static final int KEEP_EMPTY_DAYS = 8;
    // Bu kadar gün sonraki maçın haberi henüz çıkmaz.
    private static final int DAYS_AHEAD = 7;
    private static final int WAIT_SECONDS = 3;
    private static final Duration REFRESH_INTERVAL = Duration.ofMinutes(30);
    private static final Duration RETRY_INTERVAL = Duration.ofMinutes(5);
    private static final List<String> ORDER = List.of(AiScore.GPT, AiScore.GEMINI, AiScore.CLAUDE, AiScore.GROK, AiScore.KUMRU);

    private static final Pattern ENTRY = Pattern.compile("<(url|item)\\b.*?</\\1\\s*>", Pattern.CASE_INSENSITIVE | Pattern.DOTALL);
    private static final Pattern URL = Pattern.compile("<(?:loc|link)>\\s*(?:<!\\[CDATA\\[)?\\s*(?<url>[^<\\]\\s]+)", Pattern.CASE_INSENSITIVE);
    private static final Pattern TITLE = Pattern.compile("<(?:news:)?title>\\s*(?:<!\\[CDATA\\[)?(?<title>.*?)(?:\\]\\]>)?\\s*</", Pattern.CASE_INSENSITIVE | Pattern.DOTALL);
    private static final Pattern ANCHOR = Pattern.compile("<a\\b[^>]*\\bhref\\s*=\\s*[\"'](?<url>[^\"'#]+)[\"'][^>]*>(?<title>.*?)</a>", Pattern.CASE_INSENSITIVE | Pattern.DOTALL);
    private static final Pattern TAG = Pattern.compile("<[^>]*>");
    // Aksansız, küçük harfli sözcüklerde aranır.
    private static final Pattern AI = Pattern.compile("\\b(?:yapay ?zek|chatgpt|gpt|gemini|claude|grok|kumru)");
    private static final Pattern FOOTBALL = Pattern.compile("\\b(?:spor|futbol|super lig|kupa|tahmin|skor|derbi|mac(?:i|a|in|ini|inin|inda|lar\\w*)?\\b)");
    private static final Pattern MATCH = Pattern.compile("\\b(?:skor|derbi|mac(?:i|a|in|ini|inin|inda|lar\\w*)?\\b)");

    private final PublishedScoreChecker pages;
    private final StringRedisTemplate redis;
    private final JsonMapper json;
    private final Clock clock;
    private final String keyPrefix;
    private final List<String> addresses;

    /**
     * @param pages Yalnızca açık internete bağlanan sayfa okuyucu
     * @param redis Spring'in string Redis istemcisi
     * @param json JSON eşleyici
     * @param clock Saat
     * @param redisInstanceName V1'in Redis öneki
     * @param addresses Haber listelerinin adresleri, virgülle ayrılır; boşsa okunmaz
     */
    public ScoreNews(PublishedScoreChecker pages, StringRedisTemplate redis, JsonMapper json, Clock clock,
                     @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName,
                     @Value("${ScoreNews__Pages:" + DEFAULT_PAGES + "}") String addresses) {
        this.pages = pages;
        this.redis = redis;
        this.json = json;
        this.clock = clock;
        this.keyPrefix = redisInstanceName;
        this.addresses = Arrays.stream(addresses.split(",")).map(String::strip).filter(a -> !a.isEmpty()).toList();
    }

    /**
     * Listedeki bir haber.
     *
     * @param url Adresi
     * @param aboutMatch Başlığında maç, skor ya da derbi geçiyor; önce bunlar açılır
     */
    record Link(String url, boolean aboutMatch) {
    }

    // Okuma sonucu yazılan işaret v1 ile aynıdır; değeri okunmaz.
    private String checkedKey() {
        return keyPrefix + V1Keys.SCORE_NEWS_CHECKED;
    }

    /**
     * Maçın haberlerdeki skorları.
     *
     * @param match Maç
     * @return Model başına en çok bir skor, kaynağıyla; hata fırlatmaz
     */
    public List<AiScore> find(MatchSummary match) {
        try {
            List<Article> articles = stored();
            OffsetDateTime now = OffsetDateTime.now(clock);
            // Siteleri aynı anda tek istek okur; diğerleri bilinen haberlerle devam eder.
            if (!addresses.isEmpty() && match.kickoff().isAfter(now) && match.kickoff().isBefore(now.plusDays(DAYS_AHEAD))
                && Boolean.TRUE.equals(redis.opsForValue().setIfAbsent(checkedKey(), "true", RETRY_INTERVAL))) {
                articles = waitFor(pages.inBackground(() -> refresh(stored())), articles);
            }

            List<AiScore> found = List.of();
            for (Article article : articles) {
                found = merge(found, PublishedScores.scores(article, match));
            }

            return found;
        } catch (RuntimeException ex) {
            LOG.warn("AI score news for fixture " + match.id() + " could not be read: " + ex.getMessage());

            return List.of();
        }
    }

    /**
     * Bilinen skorlara, skoru olmayan modellerinkini ekler.
     *
     * @param known Bilinen skorlar; aynı modelde bunlar geçerlidir
     * @param found Eklenecek skorlar
     * @return Kartın sırasıyla skorlar
     */
    public static List<AiScore> merge(List<AiScore> known, List<AiScore> found) {
        Map<String, AiScore> scores = new LinkedHashMap<>();
        Stream.concat(known == null ? Stream.empty() : known.stream(), found.stream()).forEach(score -> scores.putIfAbsent(score.provider(), score));

        return scores.values().stream().sorted(Comparator.comparingInt(score -> ORDER.indexOf(score.provider()))).toList();
    }

    private static List<Article> waitFor(CompletableFuture<List<Article>> refresh, List<Article> known) {
        try {
            return refresh.get(WAIT_SECONDS, TimeUnit.SECONDS);
        } catch (InterruptedException ex) {
            Thread.currentThread().interrupt();
        } catch (ExecutionException | TimeoutException ex) {
            LOG.debug("News sites are still being read; known articles are used.", ex);
        }

        return known;
    }

    private List<Article> stored() {
        String text = redis.opsForValue().get(keyPrefix + V1Keys.SCORE_NEWS);

        return text == null ? List.of() : List.of(json.readValue(text, Article[].class));
    }

    // Hata olursa bilinen haberler kalır.
    private List<Article> refresh(List<Article> known) {
        try {
            List<Page> lists = pages.read(addresses);
            Set<String> opened = known.stream().map(Article::link).collect(Collectors.toSet());
            List<String> links = lists.stream().flatMap(l -> links(l.html(), l.address()).stream()).filter(l -> !opened.contains(l.url()))
                .sorted(Comparator.comparing(Link::aboutMatch).reversed()).map(Link::url).distinct().limit(MAX_ARTICLES).toList();

            LocalDate today = LocalDate.now(clock.withZone(MatchProvider.ISTANBUL));
            List<Article> read = pages.read(links).stream().map(page -> stored(page, today)).toList();
            List<Article> articles = Stream.concat(read.stream(), known.stream()).filter(a -> isKept(a, today)).limit(MAX_STORED).toList();
            redis.opsForValue().set(keyPrefix + V1Keys.SCORE_NEWS, json.writeValueAsString(articles), Duration.ofDays(KEEP_DAYS));
            if (!lists.isEmpty()) {
                redis.opsForValue().set(checkedKey(), "true", REFRESH_INTERVAL);
            }

            LOG.info("AI score news read: " + lists.size() + " of " + addresses.size() + " sites, " + read.size() + " new articles, "
                + read.stream().filter(a -> !a.text().isEmpty()).count() + " naming a model.");

            return articles;
        } catch (RuntimeException ex) {
            LOG.warn("News sites could not be read; known articles are used: " + ex.getMessage());

            return known;
        }
    }

    // Eski haber de yalnızca yeniden açılmasın diye saklanır: etiket sayfaları aylar öncesini de listeler.
    private static Article stored(Page page, LocalDate today) {
        Article article = PublishedScores.article(page.html(), page.address(), page.asked());
        if (article == null || article.text().isEmpty() || article.published().compareTo(today.minusDays(KEEP_EMPTY_DAYS).toString()) < 0) {
            return new Article(page.asked(), page.address().toASCIIString(), "", today.toString(), "", "");
        }

        return new Article(article.link(), article.url(), article.site(), article.published(), article.headline(),
            article.text().substring(0, Math.min(article.text().length(), MAX_TEXT)));
    }

    private static boolean isKept(Article article, LocalDate today) {
        try {
            return !LocalDate.parse(article.published()).isBefore(today.minusDays(article.text().isEmpty() ? KEEP_EMPTY_DAYS : KEEP_DAYS));
        } catch (DateTimeParseException ex) {
            return false;
        }
    }

    /**
     * Haber listesindeki yapay zeka ve futbol haberleri.
     *
     * @param text Site haritası, RSS ya da haberlerin listelendiği sayfa
     * @param page Listenin adresi
     * @return Haberler, listedeki sırayla
     */
    static List<Link> links(String text, URI page) {
        return entries(text, page).stream().filter(e -> AI.matcher(e.words()).find() && FOOTBALL.matcher(e.words()).find())
            .map(e -> new Link(e.url(), MATCH.matcher(e.words()).find())).toList();
    }

    /**
     * Haber listesindeki bütün haberler.
     *
     * @param text Site haritası, RSS ya da haberlerin listelendiği sayfa
     * @param page Listenin adresi
     * @return Haberler, listedeki sırayla
     */
    static List<NewsLink> entries(String text, URI page) {
        List<NewsLink> links = new ArrayList<>();
        Matcher entry = ENTRY.matcher(text);
        boolean entries = false;
        while (entry.find()) {
            entries = true;
            Matcher url = URL.matcher(entry.group());
            Matcher title = TITLE.matcher(entry.group());
            if (url.find()) {
                add(links, page, url.group("url"), title.find() ? title.group("title") : "");
            }
        }

        Matcher anchor = ANCHOR.matcher(text);
        while (!entries && anchor.find()) {
            add(links, page, anchor.group("url"), anchor.group("title"));
        }

        return links;
    }

    private static void add(List<NewsLink> links, URI page, String url, String title) {
        URI address;
        try {
            address = page.resolve(HtmlUtils.htmlUnescape(url.strip()));
        } catch (IllegalArgumentException ex) {
            return;
        }

        if (!"https".equalsIgnoreCase(address.getScheme()) && !"http".equalsIgnoreCase(address.getScheme())) {
            return;
        }

        links.add(new NewsLink(address.toASCIIString(), String.join(" ", TeamMentions.tokens(address.getPath() + " " + HtmlUtils.htmlUnescape(TAG.matcher(title).replaceAll(" "))))));
    }
}

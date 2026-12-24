package com.matchforecast.backendv2.referees;

import java.nio.charset.Charset;
import java.time.Duration;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.regex.Pattern;
import java.util.stream.Collectors;
import java.util.stream.Stream;

import com.fasterxml.jackson.annotation.JsonProperty;
import com.matchforecast.backendv2.ask.TeamMentions;
import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.GoalTypes;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.http.client.SimpleClientHttpRequestFactory;
import org.springframework.stereotype.Component;
import org.springframework.web.client.RestClient;
import org.springframework.web.util.HtmlUtils;
import tools.jackson.core.type.TypeReference;
import tools.jackson.databind.json.JsonMapper;

/**
 * Süper Lig ve 1. Lig takımlarının bu sezonki gollerinin türü (ayak, kafa, penaltı), TFF'nin fikstür ve maç sayfalarından; v1'deki GoalTypePages ile aynı kurallar ve ortak kayıt.
 * - Fikstür sayfası ligin tüm maçlarını skoruyla ve sayfa numarasıyla verir; LIST_KEEP_FOR'da bir okunur.
 * - Oynanmış maçın sayfası bir kez okunur ve MATCH_KEEP_FOR boyunca saklanır.
 * - Gol sayısı skorla uyuşmayan sayfa sayılmaz. Sayfada korner ve serbest vuruş bilgisi yoktur.
 * - Fail-open: sayfa okunamazsa o maç atlanır; MIN_MATCHES maçtan azı okunabildiyse sonuç verilmez.
 */
@Component
public class GoalTypePages {

    private static final Log LOG = LogFactory.getLog(GoalTypePages.class);

    private static final String SEASON_PAGE_URL = "https://www.tff.org/default.aspx?pageID=";
    private static final int MIN_MATCHES = 3;
    private static final int PARALLELISM = 4;
    private static final char OWN_GOAL = 'K';
    private static final Duration LIST_KEEP_FOR = Duration.ofHours(6);
    private static final Duration RETRY_INTERVAL = Duration.ofMinutes(15);
    private static final Duration MATCH_KEEP_FOR = Duration.ofDays(120);
    private static final Charset PAGE_CHARSET = Charset.forName("windows-1254");

    // API-Football lig numarası => TFF'nin fikstür sayfası.
    private static final Map<Integer, Integer> SEASON_PAGES = Map.of(203, 198, 204, 142);

    private static final Pattern MATCH = Pattern.compile("kulupId=\\d+\">([^<]+)</a></td>\\s*<td[^>]*><a href=\"[^\"]*macId=(\\d+)\">\\s*(\\d+)\\s*-\\s*(\\d+)\\s*</a></td>"
        + "\\s*<td[^>]*><a href=\"[^\"]*kulupId=\\d+\">([^<]+)</a>");
    private static final Pattern GOAL = Pattern.compile("grdTakim([12])_rptGoller_ctl\\d+_lblGol\"[^>]*>[^<]*\\(([A-Z])\\)\\s*<");

    private final StringRedisTemplate redis;
    private final JsonMapper json;
    private final RestClient rest;
    private final String keyPrefix;
    private final String matchPageUrl;

    /**
     * Fikstürdeki oynanmış bir maç (alan adları v1'in Redis kaydıyla aynı).
     *
     * @param pageId Maç sayfasının numarası
     * @param home Ev sahibi (sponsor adıyla olabilir)
     * @param away Deplasman
     * @param homeGoals Ev sahibinin golü
     * @param awayGoals Deplasmanın golü
     */
    record Played(@JsonProperty("PageId") int pageId, @JsonProperty("Home") String home, @JsonProperty("Away") String away,
                  @JsonProperty("HomeGoals") int homeGoals, @JsonProperty("AwayGoals") int awayGoals) {
    }

    /**
     * Maçın gol türleri; her gol bir harf (F: ayak, H: kafa, P: penaltı, K: kendi kalesine; rakibin hanesine yazılır).
     *
     * @param home Ev sahibinin golleri
     * @param away Deplasmanın golleri
     */
    record Codes(@JsonProperty("Home") String home, @JsonProperty("Away") String away) {
    }

    private record Club(String name, double score) {
    }

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param json JSON eşleyici
     * @param redisInstanceName V1'in Redis öneki
     * @param matchPageUrl TFF'nin maç sayfası (sonuna sayfa numarası eklenir); boşsa okunmaz
     */
    public GoalTypePages(StringRedisTemplate redis, JsonMapper json, @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName,
                         @Value("${Referees__MatchPageUrl:https://www.tff.org/Default.aspx?pageID=29&macID=}") String matchPageUrl) {
        SimpleClientHttpRequestFactory requestFactory = new SimpleClientHttpRequestFactory();
        requestFactory.setConnectTimeout(Duration.ofSeconds(3));
        requestFactory.setReadTimeout(Duration.ofSeconds(5));
        this.rest = RestClient.builder()
            .requestFactory(requestFactory)
            .defaultHeader("User-Agent", "MatchForecast/1.0 (https://matchforecast.online)")
            .build();
        this.redis = redis;
        this.json = json;
        this.keyPrefix = redisInstanceName;
        this.matchPageUrl = matchPageUrl;
    }

    /**
     * Takımın bu sezonki lig gollerinin türü.
     *
     * @param team Takımın bizdeki adı
     * @param leagueId Oynadığı lig (API-Football); bilinmiyorsa null
     * @return Gol türleri; lig kapsam dışıysa ya da veri yetersizse null
     */
    public GoalTypes find(String team, Integer leagueId) {
        Integer page = leagueId == null ? null : SEASON_PAGES.get(leagueId);
        if (page == null || matchPageUrl.isBlank()) {
            return null;
        }

        List<Played> matches = played(page);
        String club = clubName(matches, team);
        if (club == null) {
            return null;
        }

        ExecutorService pool = Executors.newFixedThreadPool(PARALLELISM);
        try {
            List<CompletableFuture<String>> goals = matches.stream().filter(m -> m.home().equals(club) || m.away().equals(club))
                .map(m -> CompletableFuture.supplyAsync(() -> goals(m, club), pool))
                .toList();

            return count(goals.stream().map(CompletableFuture::join).filter(Objects::nonNull).toList());
        } finally {
            pool.shutdown();
        }
    }

    private List<Played> played(int page) {
        String key = keyPrefix + V1Keys.GOAL_TYPE_MATCHES + page;
        String known = redis.opsForValue().get(key);
        if (known != null) {
            return json.readValue(known, new TypeReference<List<Played>>() { });
        }

        String html = read(SEASON_PAGE_URL + page);
        List<Played> matches = html == null ? List.of() : parseMatches(html);
        redis.opsForValue().set(key, json.writeValueAsString(matches), matches.isEmpty() ? RETRY_INTERVAL : LIST_KEEP_FOR);

        return matches;
    }

    private String goals(Played match, String club) {
        Codes codes = codes(match);

        return codes == null ? null : match.home().equals(club) ? codes.home() : codes.away();
    }

    private Codes codes(Played match) {
        String key = keyPrefix + V1Keys.GOAL_TYPES_OF_MATCH + match.pageId();
        String known = redis.opsForValue().get(key);
        if (known != null) {
            return json.readValue(known, Codes.class);
        }

        String html = read(matchPageUrl + match.pageId());
        Codes codes = html == null ? null : parseCodes(html);
        if (codes == null || !fitsScore(codes, match)) {
            return null;
        }

        redis.opsForValue().set(key, json.writeValueAsString(codes), MATCH_KEEP_FOR);

        return codes;
    }

    private String read(String url) {
        try {
            byte[] page = rest.get().uri(url).retrieve().body(byte[].class);

            return page == null ? null : new String(page, PAGE_CHARSET);
        } catch (RuntimeException ex) {
            LOG.warn("TFF page " + url + " could not be read; goal types are incomplete: " + ex.getMessage());

            return null;
        }
    }

    /**
     * Fikstür sayfasındaki oynanmış maçlar.
     *
     * @param html Sayfanın HTML'i
     * @return Skoru yazan maçlar
     */
    static List<Played> parseMatches(String html) {
        return List.copyOf(MATCH.matcher(html).results()
            .map(m -> new Played(Integer.parseInt(m.group(2)), text(m.group(1)), text(m.group(5)), Integer.parseInt(m.group(3)), Integer.parseInt(m.group(4))))
            .collect(Collectors.toMap(Played::pageId, m -> m, (first, second) -> first, LinkedHashMap::new)).values());
    }

    /**
     * Maç sayfasındaki gol türleri.
     *
     * @param html Sayfanın HTML'i
     * @return İki takımın golleri; golsüz takımda boş metin
     */
    static Codes parseCodes(String html) {
        return new Codes(codes(html, "1"), codes(html, "2"));
    }

    private static String codes(String html, String team) {
        return GOAL.matcher(html).results().filter(m -> m.group(1).equals(team)).map(m -> m.group(2)).collect(Collectors.joining());
    }

    /**
     * Goller maçın skorunu veriyor mu; kendi kalesine gol, atan oyuncunun takımında listelenir.
     *
     * @param codes Gol türleri
     * @param match Fikstürdeki maç
     * @return Uyuşuyorsa true
     */
    static boolean fitsScore(Codes codes, Played match) {
        return goals(codes.home(), codes.away()) == match.homeGoals() && goals(codes.away(), codes.home()) == match.awayGoals();
    }

    private static long goals(String own, String other) {
        return own.chars().filter(c -> c != OWN_GOAL).count() + other.chars().filter(c -> c == OWN_GOAL).count();
    }

    /**
     * Takımın sayfadaki adı.
     *
     * @param matches Ligin oynanmış maçları
     * @param team Takımın bizdeki adı
     * @return En çok uyan ad; hiçbiri ya da birden fazlası aynı derecede uyuyorsa null
     */
    static String clubName(List<Played> matches, String team) {
        List<Club> best = matches.stream().flatMap(m -> Stream.of(m.home(), m.away())).distinct()
            .map(name -> new Club(name, TeamMentions.score(TeamMentions.tokens(name), team, "")))
            .filter(club -> club.score() > 0)
            .sorted(Comparator.comparingDouble(Club::score).reversed())
            .limit(2)
            .toList();

        return best.isEmpty() || (best.size() == 2 && best.get(0).score() <= best.get(1).score()) ? null : best.get(0).name();
    }

    /**
     * Takımın gollerini türüne göre sayar.
     *
     * @param matches Takımın maç maç gol harfleri
     * @return Sayılar; maç sayısı yetersizse null
     */
    static GoalTypes count(List<String> matches) {
        return matches.size() < MIN_MATCHES ? null : new GoalTypes(matches.size(), count(matches, 'F'), count(matches, 'H'), count(matches, 'P'));
    }

    private static int count(List<String> matches, char code) {
        return (int) matches.stream().flatMapToInt(String::chars).filter(c -> c == code).count();
    }

    private static String text(String html) {
        return HtmlUtils.htmlUnescape(html).strip().replaceAll("\\s+", " ");
    }
}

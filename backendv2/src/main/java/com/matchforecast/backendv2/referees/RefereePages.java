package com.matchforecast.backendv2.referees;

import java.nio.charset.Charset;
import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.format.DateTimeFormatter;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.stream.Collectors;

import com.fasterxml.jackson.annotation.JsonProperty;
import com.matchforecast.backendv2.ask.TeamMentions;
import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.config.ApiFootballProperties;
import com.matchforecast.backendv2.jobs.PopularLeagues;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.RefereeInfo;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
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
 * Türkiye lig ve kupa maçlarının hakem, VAR ve AVAR atamaları, TFF'nin "Haftanın Hakemleri" sayfasından; v1'deki RefereePages ile aynı kurallar ve ortak kayıt.
 * - Sayfa en sık REFRESH_INTERVAL'de bir okunur ve bugün ile sonraki iki günün maçlarıyla (gün, takım adı, başlama saati) eşleştirilir.
 * - Sonuç fikstür numarası => atama olarak saklanır; maç sayfadan düşse de eski kayıt korunur.
 * - Öncelik: bu sayfa, API-Football, araştırmanın (Gemini) bulduğu. Kart ortalamaları ve tarz araştırmadan gelmeye devam eder.
 * - Fail-open: sayfa okunamazsa son bilinen atamalar kullanılır, RETRY_INTERVAL sonra yeniden denenir.
 */
@Component
public class RefereePages {

    public static final String COUNTRY = "tr";

    private static final Log LOG = LogFactory.getLog(RefereePages.class);

    // Araştırma maça iki gün kala başlar (Absences:PreliminaryDaysAhead).
    private static final int DAYS_AHEAD = 2;
    private static final Duration REFRESH_INTERVAL = Duration.ofHours(3);
    private static final Duration RETRY_INTERVAL = Duration.ofMinutes(15);
    private static final Duration KEEP_FOR = Duration.ofDays(30);
    private static final Charset PAGE_CHARSET = Charset.forName("windows-1254");
    private static final Locale TURKISH = Locale.forLanguageTag("tr-TR");
    private static final DateTimeFormatter KICKOFF = DateTimeFormatter.ofPattern("dd.MM.yyyy HH:mm");

    // Sayfadaki organizasyonlar; altyapı ve kadın ligleri sayfada yoktur, aynı kulüplerin o maçları eşleşmemeli.
    private static final Set<String> LEAGUES = Set.of("super lig", "1 lig", "2 lig", "3 lig", "super cup");

    private static final Pattern DATE = Pattern.compile("(\\d{2}\\.\\d{2}\\.\\d{4})");
    private static final Pattern HOUR = Pattern.compile(">\\s*(\\d{2}:\\d{2})\\s*<");
    private static final Pattern HOME = Pattern.compile("hypEvSahibi\"[^>]*>([^<]+)<");
    private static final Pattern AWAY = Pattern.compile("hypMisafir\"[^>]*>([^<]+)<");

    private static final Pattern MATCH_PAGE = Pattern.compile("macID=(\\d+)");

    // H: orta hakem, V: VAR, A: AVAR (Y: yardımcı, D: dördüncü hakem kullanılmaz).
    private static final Pattern OFFICIAL = Pattern.compile(">\\s*\\(([HVA])\\)\\s*([^<]+)<");

    private final MatchProvider matches;
    private final StringRedisTemplate redis;
    private final JsonMapper json;
    private final Clock clock;
    private final RestClient rest;
    private final String keyPrefix;
    private final String pageUrl;
    private final boolean enabled;

    /**
     * Bir maçın atamaları (alan adları v1'in Redis kaydıyla aynı).
     *
     * @param referee Orta hakem
     * @param var VAR hakemi; yoksa null
     * @param avar AVAR; yoksa null
     * @param matchPageId TFF'deki maç sayfasının numarası (resmi 11 için; LineupPages); eski kayıtlarda null
     */
    public record Officials(@JsonProperty("Referee") String referee, @JsonProperty("Var") String var, @JsonProperty("Avar") String avar,
                            @JsonProperty("MatchPageId") Integer matchPageId) {

        /**
         * Maç sayfası bilinmeyen atama.
         */
        public Officials(String referee, String var, String avar) {
            this(referee, var, avar, null);
        }
    }

    /**
     * Sayfadaki bir maç.
     *
     * @param kickoff Başlama zamanı (Türkiye saati)
     * @param homeTeam Ev sahibi (sponsor adıyla olabilir)
     * @param awayTeam Deplasman
     * @param officials Atamalar
     */
    record Listing(LocalDateTime kickoff, String homeTeam, String awayTeam, Officials officials) {
    }

    private record Pair(int matchId, Listing listing, double score) {
    }

    /**
     * @param matches Maç sağlayıcı
     * @param redis Spring'in string Redis istemcisi
     * @param json JSON eşleyici
     * @param clock Saat
     * @param apiFootball API-Football ayarları (anahtar yoksa sayfa okunmaz)
     * @param redisInstanceName V1'in Redis öneki
     * @param pageUrl TFF'nin haftanın hakemleri sayfası; boşsa okunmaz
     */
    public RefereePages(MatchProvider matches, StringRedisTemplate redis, JsonMapper json, Clock clock, ApiFootballProperties apiFootball,
                        @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName,
                        @Value("${Referees__PageUrl:https://www.tff.org/default.aspx?pageID=600}") String pageUrl) {
        SimpleClientHttpRequestFactory requestFactory = new SimpleClientHttpRequestFactory();
        requestFactory.setConnectTimeout(Duration.ofSeconds(3));
        requestFactory.setReadTimeout(Duration.ofSeconds(5));
        this.rest = RestClient.builder()
            .requestFactory(requestFactory)
            .defaultHeader("User-Agent", "MatchForecast/1.0 (https://matchforecast.online)")
            .build();
        this.matches = matches;
        this.redis = redis;
        this.json = json;
        this.clock = clock;
        this.keyPrefix = redisInstanceName;
        this.pageUrl = pageUrl;
        this.enabled = !pageUrl.isBlank() && apiFootball.apiKey() != null && !apiFootball.apiKey().isBlank();
    }

    /**
     * Maçın atamaları; süresi geldiyse önce sayfa okunur.
     *
     * @param match Maç
     * @return Atamalar; Türkiye lig / kupa maçı değilse ya da bilinmiyorsa null
     */
    public Officials find(MatchSummary match) {
        return covers(match) ? officials().get(match.id()) : null;
    }

    private Map<Integer, Officials> officials() {
        Map<Integer, Officials> known = new HashMap<>();
        try {
            String text = redis.opsForValue().get(keyPrefix + V1Keys.REFEREE_PAGES);
            if (text != null) {
                known.putAll(json.readValue(text, new TypeReference<Map<Integer, Officials>>() { }));
            }

            // Sayfayı aynı anda tek istek okur; diğerleri bilinen atamalarla devam eder.
            String checkedKey = keyPrefix + V1Keys.REFEREE_PAGES_CHECKED;
            if (!enabled || !Boolean.TRUE.equals(redis.opsForValue().setIfAbsent(checkedKey, "true", RETRY_INTERVAL))) {
                return known;
            }

            byte[] page = rest.get().uri(pageUrl).retrieve().body(byte[].class);
            List<Listing> listings = parse(page == null ? "" : new String(page, PAGE_CHARSET));
            if (listings.isEmpty()) {
                LOG.warn("Referee page " + pageUrl + " has no assignments; it may be out of season or its format may have changed.");
            }

            LocalDate today = LocalDate.now(clock.withZone(MatchProvider.ISTANBUL));
            for (LocalDate date : today.datesUntil(today.plusDays(DAYS_AHEAD + 1)).toList()) {
                if (listings.stream().anyMatch(listing -> listing.kickoff().toLocalDate().equals(date))) {
                    known.putAll(match(listings, matches.getMatches(date)));
                }
            }

            redis.opsForValue().set(keyPrefix + V1Keys.REFEREE_PAGES, json.writeValueAsString(known), KEEP_FOR);
            redis.opsForValue().set(checkedKey, "true", REFRESH_INTERVAL);
            LOG.info("Referee page read: " + listings.size() + " listings, " + known.size() + " assignments known.");
        } catch (RuntimeException ex) {
            LOG.warn("Referee page could not be read; known assignments are used: " + ex.getMessage());
        }

        return known;
    }

    /**
     * Sayfadaki maçlar; saati ya da orta hakemi açıklanmamış maç atlanır.
     *
     * @param html Sayfanın HTML'i
     * @return Hakemi belli maçlar
     */
    static List<Listing> parse(String html) {
        List<Listing> listings = new ArrayList<>();
        String[] rows = html.split("haftaninMaclariMaclarTarih");
        for (int i = 1; i < rows.length; i++) {
            String home = first(HOME, rows[i]);
            String away = first(AWAY, rows[i]);
            Map<String, String> roles = OFFICIAL.matcher(rows[i]).results()
                .collect(Collectors.toMap(result -> result.group(1), result -> personName(result.group(2)), (a, b) -> a));
            LocalDateTime kickoff = kickoff(first(DATE, rows[i]) + " " + first(HOUR, rows[i]));
            String pageId = first(MATCH_PAGE, rows[i]);
            if (!home.isEmpty() && !away.isEmpty() && roles.containsKey("H") && kickoff != null) {
                listings.add(new Listing(kickoff, HtmlUtils.htmlUnescape(home).strip(), HtmlUtils.htmlUnescape(away).strip(),
                    new Officials(roles.get("H"), roles.get("V"), roles.get("A"), pageId.isEmpty() ? null : Integer.valueOf(pageId))));
            }
        }

        return listings;
    }

    /**
     * Büyük harfli adı düzeltir: "ALPASLAN  ŞEN" => "Alpaslan Şen".
     *
     * @param text Sayfadaki ad
     * @return Baş harfleri büyük ad
     */
    static String personName(String text) {
        return Arrays.stream(HtmlUtils.htmlUnescape(text).strip().split("\\s+"))
            .map(word -> word.substring(0, 1).toUpperCase(TURKISH) + word.substring(1).toLowerCase(TURKISH))
            .collect(Collectors.joining(" "));
    }

    private static String first(Pattern pattern, String text) {
        Matcher matcher = pattern.matcher(text);

        return matcher.find() ? matcher.group(1) : "";
    }

    private static LocalDateTime kickoff(String text) {
        try {
            return LocalDateTime.parse(text, KICKOFF);
        } catch (DateTimeParseException ex) {
            return null;
        }
    }

    /**
     * Sayfadaki maçları günün maçlarıyla eşleştirir. İki takım da tanınmalıdır; yalnızca biri tanınıyorsa başlama saati de aynı olmalıdır.
     * En çok uyan çift önce alınır ve her satır tek maça gider: yanlış hakem göstermektense atama boş kalır.
     *
     * @param listings Sayfadaki maçlar
     * @param matches Günün maçları
     * @return Fikstür numarası => atamalar
     */
    static Map<Integer, Officials> match(List<Listing> listings, List<MatchSummary> matches) {
        List<Pair> pairs = matches.stream().filter(RefereePages::covers)
            .flatMap(match -> listings.stream().map(listing -> new Pair(match.id(), listing, score(listing, match))))
            .filter(pair -> pair.score() > 0)
            .sorted(Comparator.comparingDouble(Pair::score).reversed())
            .toList();
        Map<Integer, Officials> result = new HashMap<>();
        Set<Listing> used = new HashSet<>();
        for (Pair pair : pairs) {
            if (!result.containsKey(pair.matchId()) && used.add(pair.listing())) {
                result.put(pair.matchId(), pair.listing().officials());
            }
        }

        return result;
    }

    /**
     * Rapordaki hakemi resmi atamayla günceller. Araştırma başka bir hakem bulduysa onun istatistikleri ve VAR bilgisi atılır.
     *
     * @param report Araştırma raporu
     * @param officials Resmi atama; bilinmiyorsa null (rapor değişmez)
     * @return Güncel rapor
     */
    public static AbsenceReport withOfficials(AbsenceReport report, Officials officials) {
        if (officials == null) {
            return report;
        }

        RefereeInfo found = report.referee();
        RefereeInfo referee = found != null && found.name() != null && RefereeRecords.sameReferee(found.name(), officials.referee()) ? found
            : new RefereeInfo(officials.referee(), null, null, null, null, null, null, null, null, null, null, null, null);

        return report.withReferee(referee.withOfficials(officials.referee(), officials.var() == null ? referee.var() : officials.var(),
            officials.avar() == null ? referee.avar() : officials.avar(), referee.country() == null ? COUNTRY : referee.country()));
    }

    private static boolean covers(MatchSummary match) {
        if (PopularLeagues.isTurkishCup(match)) {
            return true;
        }

        return "Turkey".equalsIgnoreCase(match.country()) && match.league() != null
            && LEAGUES.contains(TeamMentions.tokens(match.league()).stream().limit(2).collect(Collectors.joining(" ")));
    }

    private static double score(Listing listing, MatchSummary match) {
        LocalDateTime kickoff = match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDateTime();
        if (!kickoff.toLocalDate().equals(listing.kickoff().toLocalDate())) {
            return 0;
        }

        double home = TeamMentions.score(TeamMentions.tokens(listing.homeTeam()), match.homeTeam(), "");
        double away = TeamMentions.score(TeamMentions.tokens(listing.awayTeam()), match.awayTeam(), "");

        return (home > 0 && away > 0) || kickoff.equals(listing.kickoff()) ? home + away : 0;
    }
}

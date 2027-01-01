package com.matchforecast.backendv2.matches;

import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.format.DateTimeFormatter;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.function.Function;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import com.matchforecast.backendv2.ask.TeamMentions;
import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.config.ApiFootballProperties;
import com.matchforecast.backendv2.jobs.PopularLeagues;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.http.client.SimpleClientHttpRequestFactory;
import org.springframework.stereotype.Component;
import org.springframework.web.client.RestClient;
import org.springframework.web.util.HtmlUtils;
import tools.jackson.databind.json.JsonMapper;

/**
 * Maçların yayıncı kanalı, yayıncıların kendi sayfalarından: Türkiye Kupası (A Spor fikstürü) ve beIN SPORTS'un haftalık listesindeki ligler (COMPETITIONS); v1'deki BroadcastPages ile aynı kurallar.
 * - Sayfalar en sık REFRESH_INTERVAL'de bir okunur ve bugünün ve yarının maçlarıyla (lig, gün, takım adı) eşleştirilir; ek API-Football isteği gerekmez (günün listesi önbellektedir).
 * - Sonuç fikstür numarası => kanal olarak saklanır. Biten maç sayfadan düştüğü için eski kayıtlar korunur, yenileri üzerine yazılır. Kayıt v1 ile ortaktır (v1 önekiyle).
 * - Öncelik: panelden elle girilen kanal, bu sayfalar, araştırmanın (Gemini) bulduğu kanal.
 * - Fail-open: okunamayan sayfa ötekini etkilemez; son bilinen kanallar kullanılır, RETRY_INTERVAL sonra yeniden denenir.
 */
@Component
public class BroadcastPages {

    private static final Log LOG = LogFactory.getLog(BroadcastPages.class);
    private static final Duration REFRESH_INTERVAL = Duration.ofHours(3);
    private static final Duration RETRY_INTERVAL = Duration.ofMinutes(15);
    private static final Duration KEEP_FOR = Duration.ofDays(30);
    private static final DateTimeFormatter KICKOFF = DateTimeFormatter.ofPattern("d MMMM yyyy HH:mm", Locale.forLanguageTag("tr-TR"));

    private static final Pattern CUP_DATE = Pattern.compile("class=\"info\">\\s*(\\d{1,2} \\p{L}+ \\d{4})");
    private static final Pattern CUP_HOUR = Pattern.compile("class=\"hour\">\\s*(\\d{2}:\\d{2})");
    private static final Pattern CUP_TEAM = Pattern.compile("class=\"team\">\\s*([^<]+?)\\s*</span>");
    private static final Pattern CUP_CHANNEL = Pattern.compile("class=\"channel\">\\s*<img[^>]*\\salt=\"([^\"]+)\"[^>]*>");
    private static final Pattern SCRIPT = Pattern.compile("<(script|style)[^>]*>.*?</\\1>", Pattern.DOTALL | Pattern.CASE_INSENSITIVE);
    private static final Pattern LINE_BREAK = Pattern.compile("<br\\s*/?>|</(p|div|li|h\\d)>", Pattern.CASE_INSENSITIVE);
    private static final Pattern TAG = Pattern.compile("<[^>]+>");
    private static final Pattern LEAGUE_MATCH = Pattern.compile("^(\\d{2}:\\d{2})\\s*\\|\\s*(.+?)\\s+[-–]\\s+(.+?)\\s*[|(]\\s*([^|()]+?)\\)?$");
    private static final Pattern LEAGUE_DATE = Pattern.compile("^(\\d{1,2} \\p{L}+ \\d{4})(\\s+\\p{L}+)?$");
    private static final Pattern ROUND = Pattern.compile("\\s*[-–]?\\s*\\([^)]*\\)\\s*$");
    private static final Pattern RESOLUTION = Pattern.compile("\\s*-\\s*4K\\b", Pattern.CASE_INSENSITIVE);

    static final Competition TURKISH_CUP = new Competition("turkiye kupasi", "Turkey", "cup");

    // Listede olmayan başlıklar (basketbol, hentbol, "PREMIER LEAGUE EXTRA") atlanır: aynı kulübün başka daldaki maçı karışmasın.
    private static final List<Competition> COMPETITIONS = List.of(
        new Competition("super lig", "Turkey", "super lig"),
        new Competition("1 lig", "Turkey", "1 lig"),
        new Competition("premier league", "England", "premier league"),
        new Competition("championship", "England", "championship"),
        new Competition("liga portugal", "Portugal", "primeira liga"),
        new Competition("ligue 1", "France", "ligue 1"),
        new Competition("ligue 2", "France", "ligue 2"));

    private static final Set<String> OTHER_SPORTS = Set.of("basketbol", "voleybol", "hentbol", "kadin", "kadinlar");

    private final MatchProvider matches;
    private final StringRedisTemplate redis;
    private final JsonMapper json;
    private final Clock clock;
    private final RestClient rest;
    private final String keyPrefix;
    private final String cupPageUrl;
    private final String leaguePageUrl;
    private final boolean enabled;

    /**
     * Sayfadaki turnuva.
     *
     * @param heading beIN SPORTS başlığının sonu, sade biçimde ("TRENDYOL SÜPER LİG - (17. HAFTA)" => "super lig")
     * @param country API-Football ülkesi
     * @param league API-Football lig adı, sade biçimde
     */
    record Competition(String heading, String country, String league) {
    }

    /**
     * Sayfadaki bir maç.
     *
     * @param competition Turnuva
     * @param kickoff Başlama zamanı (Türkiye saati)
     * @param homeTeam Ev sahibi (sponsor adıyla olabilir)
     * @param awayTeam Deplasman
     * @param channel Kanal
     */
    record Listing(Competition competition, LocalDateTime kickoff, String homeTeam, String awayTeam, String channel) {
    }

    /**
     * @param matches Maç sağlayıcı
     * @param redis Spring'in string Redis istemcisi
     * @param json JSON eşleyici
     * @param clock Saat
     * @param apiFootball API-Football ayarları (anahtar yoksa sayfalar okunmaz)
     * @param redisInstanceName V1'in Redis öneki
     * @param cupPageUrl Türkiye Kupası sayfası; boşsa okunmaz
     * @param leaguePageUrl beIN SPORTS haftalık listesi; boşsa okunmaz (sondaki numara haftalık artmaz, aynı sayfa güncellenir)
     */
    public BroadcastPages(MatchProvider matches, StringRedisTemplate redis, JsonMapper json, Clock clock, ApiFootballProperties apiFootball,
                          @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName,
                          @Value("${Broadcasts__CupPageUrl:https://www.aspor.com.tr/turkiye-kupasi/fikstur}") String cupPageUrl,
                          @Value("${Broadcasts__LeaguePageUrl:https://beinsports.com.tr/haber/bu-hafta-hangi-mac-hangi-kanalda-23}") String leaguePageUrl) {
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
        this.cupPageUrl = cupPageUrl;
        this.leaguePageUrl = leaguePageUrl;
        this.enabled = apiFootball.apiKey() != null && !apiFootball.apiKey().isBlank();
    }

    /**
     * Kanalı bilinmeyen ya da yalnızca Sky Sports (İngiltere) olarak bulunan İngiltere Championship maçında Türkiye'deki yayıncı da yazılır: "S Sport Plus, Sky Sports".
     * Yalnızca gösterilirken eklenir, tahmine kaydedilmez; kanal sonradan bulunursa onun yerini alır.
     *
     * @param match Maç
     * @param channel Yayıncının sayfasında ya da araştırmada bulunan kanal; yoksa null
     * @return Gösterilecek kanal; bilinmiyorsa ve ligin varsayılanı yoksa null
     */
    public static String withDefault(MatchSummary match, String channel) {
        boolean championship = match != null && "England".equalsIgnoreCase(match.country()) && "Championship".equalsIgnoreCase(match.league());

        return championship && (channel == null || channel.isBlank() || "Sky Sports".equalsIgnoreCase(channel.trim())) ? "S Sport Plus, Sky Sports" : channel;
    }

    /**
     * @return Fikstür numarasına göre kanallar (süresi geldiyse önce sayfalar okunur); bilinmiyorsa boş
     */
    public Map<Integer, String> broadcasts() {
        Map<Integer, String> known = new HashMap<>();
        try {
            known.putAll(stored());
            // Sayfaları aynı anda tek istek okur; diğerleri bilinen kanallarla devam eder.
            String checkedKey = keyPrefix + V1Keys.BROADCAST_PAGES_CHECKED;
            if (!enabled || !Boolean.TRUE.equals(redis.opsForValue().setIfAbsent(checkedKey, "true", RETRY_INTERVAL))) {
                return known;
            }

            List<Listing> cup = read(cupPageUrl, BroadcastPages::parseCup);
            List<Listing> leagues = read(leaguePageUrl, BroadcastPages::parseLeagues);
            List<Listing> listings = new ArrayList<>(cup == null ? List.of() : cup);
            listings.addAll(leagues == null ? List.of() : leagues);

            LocalDate today = LocalDate.now(clock.withZone(MatchProvider.ISTANBUL));
            for (LocalDate date : List.of(today, today.plusDays(1))) {
                if (listings.stream().anyMatch(listing -> listing.kickoff().toLocalDate().equals(date))) {
                    known.putAll(match(listings, matches.getMatches(date)));
                }
            }

            Map<String, String> stored = new HashMap<>();
            known.forEach((id, channel) -> stored.put(String.valueOf(id), channel));
            redis.opsForValue().set(keyPrefix + V1Keys.BROADCAST_PAGES, json.writeValueAsString(stored), KEEP_FOR);
            if (cup != null && leagues != null) {
                redis.opsForValue().set(checkedKey, "true", REFRESH_INTERVAL);
            }

            LOG.info("Broadcaster pages read: " + listings.size() + " listings, " + known.size() + " channels known.");
        } catch (RuntimeException ex) {
            LOG.warn("Broadcaster pages could not be matched; known channels are used: " + ex.getMessage());
        }

        return known;
    }

    private Map<Integer, String> stored() {
        String text = redis.opsForValue().get(keyPrefix + V1Keys.BROADCAST_PAGES);
        Map<Integer, String> channels = new HashMap<>();
        if (text != null) {
            json.readValue(text, Map.class).forEach((id, channel) -> channels.put(Integer.valueOf(String.valueOf(id)), String.valueOf(channel)));
        }

        return channels;
    }

    // Okunamayan sayfa null (yakında yeniden denenir); adresi boş olan sayfa boş liste.
    private List<Listing> read(String url, Function<String, List<Listing>> parse) {
        if (url.isBlank()) {
            return List.of();
        }

        try {
            return parse.apply(rest.get().uri(url).retrieve().body(String.class));
        } catch (RuntimeException ex) {
            LOG.warn("Broadcaster page " + url + " could not be read: " + ex.getMessage());

            return null;
        }
    }

    /**
     * A Spor'un Türkiye Kupası fikstürünü okur; zamanı, iki takımı ya da kanalı okunamayan satır atlanır.
     *
     * @param html Sayfanın HTML'i
     * @return Kanalı belli maçlar
     */
    static List<Listing> parseCup(String html) {
        List<Listing> listings = new ArrayList<>();
        String[] frames = (html == null ? "" : html).split("class=\"fixFrame");
        for (int i = 1; i < frames.length; i++) {
            String frame = HtmlUtils.htmlUnescape(frames[i]);
            List<String> teams = CUP_TEAM.matcher(frame).results().map(result -> result.group(1)).toList();
            String channel = first(CUP_CHANNEL, frame);
            LocalDateTime kickoff = kickoff(first(CUP_DATE, frame), first(CUP_HOUR, frame));
            if (teams.size() >= 2 && !channel.isEmpty() && kickoff != null) {
                listings.add(new Listing(TURKISH_CUP, kickoff, teams.get(0), teams.get(1), channel.strip()));
            }
        }

        return listings;
    }

    /**
     * beIN SPORTS'un haftalık listesini okur: turnuva başlığı, gün ve "saat | EV SAHİBİ - DEPLASMAN | kanal" (eskiden "... (kanal)") satırları. Yalnızca COMPETITIONS'taki ligler alınır.
     *
     * @param html Sayfanın HTML'i
     * @return Kanalı belli maçlar
     */
    static List<Listing> parseLeagues(String html) {
        List<Listing> listings = new ArrayList<>();
        Competition competition = null;
        String date = "";
        String lines = LINE_BREAK.matcher(SCRIPT.matcher(html == null ? "" : html).replaceAll("")).replaceAll("\n");
        String text = HtmlUtils.htmlUnescape(TAG.matcher(lines).replaceAll("")).replace('\u00a0', ' ');
        for (String line : text.lines().map(String::strip).filter(value -> !value.isEmpty()).toList()) {
            Matcher match = LEAGUE_MATCH.matcher(line);
            Matcher day = LEAGUE_DATE.matcher(line);
            if (match.find()) {
                LocalDateTime kickoff = kickoff(date, match.group(1));
                if (competition != null && kickoff != null) {
                    listings.add(new Listing(competition, kickoff, match.group(2), match.group(3), channel(match.group(4))));
                }
            } else if (day.find()) {
                date = day.group(1);
            } else {
                // Diğer her satır yeni bir bölümdür; tanınmayan bölümün maçları önceki lige yazılmaz.
                competition = competitionOf(line);
                date = "";
            }
        }

        return listings;
    }

    private static Competition competitionOf(String heading) {
        List<String> words = TeamMentions.tokens(ROUND.matcher(heading).replaceAll(""));
        String name = " " + String.join(" ", words);
        if (words.stream().anyMatch(OTHER_SPORTS::contains)) {
            return null;
        }

        return COMPETITIONS.stream().filter(competition -> name.endsWith(" " + competition.heading())).findFirst().orElse(null);
    }

    // "beIN SPORTS 3 - 4K" => "beIN SPORTS 3"; "A & B" => "A, B".
    private static String channel(String text) {
        return RESOLUTION.matcher(text).replaceAll("").replace(" & ", ", ").strip();
    }

    private static String first(Pattern pattern, String text) {
        Matcher matcher = pattern.matcher(text);

        return matcher.find() ? matcher.group(1) : "";
    }

    private static LocalDateTime kickoff(String date, String hour) {
        try {
            return LocalDateTime.parse(date + " " + hour, KICKOFF);
        } catch (DateTimeParseException ex) {
            return null;
        }
    }

    /**
     * Sayfalardaki maçları günün maçlarıyla eşleştirir: aynı turnuva ve gün, takım adları en çok uyan maç ("Çaykur Rizespor" => "Rizespor").
     * İki takım da tanınmalıdır; yalnızca biri tanınıyorsa ("Vitoria SC" / "Guimaraes") başlama saati de aynı olmalıdır.
     *
     * @param listings Sayfalardaki maçlar
     * @param matches Günün maçları
     * @return Fikstür numarası => kanal
     */
    static Map<Integer, String> match(List<Listing> listings, List<MatchSummary> matches) {
        Map<Integer, String> channels = new HashMap<>();
        for (MatchSummary match : matches) {
            double best = 0;
            for (Listing listing : listings) {
                double score = covers(listing.competition(), match) ? score(listing, match) : 0;
                if (score > best) {
                    best = score;
                    channels.put(match.id(), listing.channel());
                }
            }
        }

        return channels;
    }

    private static boolean covers(Competition competition, MatchSummary match) {
        if (competition.equals(TURKISH_CUP)) {
            return PopularLeagues.isTurkishCup(match);
        }

        return competition.country().equalsIgnoreCase(match.country())
            && match.league() != null && String.join(" ", TeamMentions.tokens(match.league())).equals(competition.league());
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

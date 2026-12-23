package com.matchforecast.backendv2.matches;

import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.Collection;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.Set;
import java.util.concurrent.CompletableFuture;
import java.util.function.Predicate;
import java.util.regex.MatchResult;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.stream.Collectors;
import java.util.stream.Stream;

import com.fasterxml.jackson.annotation.JsonProperty;
import com.matchforecast.backendv2.ask.TeamMentions;
import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.config.ApiFootballProperties;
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
 * Türkiye liglerinin (Süper Lig, 1. Lig, 2. Lig) güncel teknik direktörleri, Transfermarkt'ın lig sayfalarından; v1'deki CoachPages ile aynı kurallar ve ortak kayıt.
 * - Neden: API-Football'un kaydı aylarca eski kalabiliyor, alt liglerde ilk 11 de yayımlanmıyor. Elle liste tutulmaz.
 * - Sayfalar en sık REFRESH_INTERVAL'de bir okunur; "Görev süresi" hocanın başladığı günü verir. Hoca yalnızca o günden sonraki maçlarda kullanılır.
 * - Hoca değişince eski kayıt silinmez, yenisi eklenir: eski maçlar kendi hocasını göstermeye devam eder.
 * - 2. Lig sayfaları görevinden alınanları da listeler: yerine gelen yoksa coach null'dur ve ad boş gösterilir (ayrılan hoca gösterilmez).
 * - Fail-open: okunamayan sayfa ötekileri etkilemez; SEEN_FOR_DAYS boyunca görülmeyen kayıt (sayfa kapandı, kulüp lig değiştirdi) kullanılmaz.
 */
@Component
public class CoachPages {

    private static final Log LOG = LogFactory.getLog(CoachPages.class);
    private static final String TURKEY = "Turkey";
    private static final String SPOR = "spor";
    // Bir lig sayfasında bundan az hoca okunduysa sayfanın biçimi değişmiştir; okunamadı sayılır.
    private static final int MIN_COACHES = 10;
    private static final int SEEN_FOR_DAYS = 14;
    private static final Duration REFRESH_INTERVAL = Duration.ofHours(12);
    private static final Duration RETRY_INTERVAL = Duration.ofHours(1);
    private static final Duration KEEP_FOR = Duration.ofDays(400);
    // Kulüp adında ayırt edici olmayan sözcükler.
    private static final Set<String> NOISE = Set.of("fk", "sk", "jk", "fc", "as", "bb", "spor", "kulubu", "s", "k", "a");

    private static final Pattern REMOVED = Pattern.compile("<h[12][^>]*>\\s*Görevinden alınan");
    private static final Pattern ROW = Pattern.compile("<tr class=\"?(?:odd|even)\"?>");
    private static final Pattern COACH = Pattern.compile("href=\"/[^\"]*/profil/trainer/(\\d+)\">([^<]+)</a>");
    private static final Pattern CLUB = Pattern.compile("title=\"([^\"]+)\" href=\"/[^\"]*/startseite/verein/\\d+\"");
    private static final Pattern YEARS = Pattern.compile("(\\d+) yıl(?!\\p{L})");
    private static final Pattern MONTHS = Pattern.compile("(\\d+) ay(?!\\p{L})");
    private static final Pattern DAYS = Pattern.compile("(\\d+) gün(?!\\p{L})");
    private static final Pattern DIGITS_BEFORE_LETTER = Pattern.compile("(\\d)(?=\\p{L})");
    private static final Pattern SQUAD = Pattern.compile("u\\d\\d|w|b|ii|iii|women|kadin|reserves?|youth");
    private static final Pattern YEAR = Pattern.compile("\\d{3,}");

    private final RestClient rest;
    private final StringRedisTemplate redis;
    private final JsonMapper json;
    private final Clock clock;
    private final String keyPrefix;
    private final List<String> pageUrls;
    private final boolean enabled;

    /**
     * Bir kulübün hocası; Redis'te v1 ile aynı alan adlarıyla (PascalCase) saklanır.
     *
     * @param club Transfermarkt'taki kulüp adı
     * @param coach Hoca; görevden alındı ve yerine gelen yoksa null
     * @param since Göreve başladığı gün (boşalan görevde fark edildiği gün)
     * @param transfermarktId Hocanın Transfermarkt numarası
     * @param seen Sayfada en son görüldüğü gün
     */
    public record Entry(@JsonProperty("Club") String club, @JsonProperty("Coach") String coach, @JsonProperty("Since") LocalDate since,
                        @JsonProperty("TransfermarktId") Integer transfermarktId, @JsonProperty("Seen") LocalDate seen) {
    }

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param json JSON eşleyici
     * @param clock Saat
     * @param apiFootball API-Football ayarları (anahtar yoksa sayfalar okunmaz)
     * @param redisInstanceName V1'in Redis öneki
     * @param pageUrls Lig sayfaları, virgülle ayrılır; boşsa okunmaz
     */
    public CoachPages(StringRedisTemplate redis, JsonMapper json, Clock clock, ApiFootballProperties apiFootball,
                      @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName,
                      @Value("${Coaches__PageUrls:https://www.transfermarkt.com.tr/super-lig/trainer/pokalwettbewerb/TR1,"
                          + "https://www.transfermarkt.com.tr/super-lig/trainer/pokalwettbewerb/TR2,"
                          + "https://www.transfermarkt.com.tr/2-lig-kirmizi/trainervergleich/wettbewerb/TR3A,"
                          + "https://www.transfermarkt.com.tr/2-lig-kirmizi/trainervergleich/wettbewerb/TR3B}") String pageUrls) {
        SimpleClientHttpRequestFactory requestFactory = new SimpleClientHttpRequestFactory();
        requestFactory.setConnectTimeout(Duration.ofSeconds(3));
        requestFactory.setReadTimeout(Duration.ofSeconds(5));
        this.rest = RestClient.builder()
            .requestFactory(requestFactory)
            .defaultHeader("User-Agent", "MatchForecast/1.0 (https://matchforecast.online)")
            .build();
        this.redis = redis;
        this.json = json;
        this.clock = clock;
        this.keyPrefix = redisInstanceName;
        this.pageUrls = Stream.of(pageUrls.split(",")).map(String::strip).filter(url -> !url.isEmpty()).toList();
        this.enabled = apiFootball.apiKey() != null && !apiFootball.apiKey().isBlank();
    }

    /**
     * Takımın maç günündeki hocası; süresi geldiyse önce sayfalar okunur.
     *
     * @param match Maç
     * @param team Maçın takımlarından biri
     * @return Kayıt (coach null ise görev boş); takım sayfalarda yoksa null
     */
    public Entry find(MatchSummary match, String team) {
        return find(entries(), team, match.country(), match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate());
    }

    /**
     * Hocanın Transfermarkt numarası; yalnızca bilinen kayıtlardan, sayfa okunmaz.
     *
     * @param name Ekrandaki hoca adı
     * @return Numara; bilinmiyorsa null
     */
    public Integer transfermarktId(String name) {
        if (name == null || name.isBlank()) {
            return null;
        }

        List<String> words = TeamMentions.tokens(name);
        try {
            return stored().stream()
                .filter(entry -> entry.coach() != null && TeamMentions.tokens(entry.coach()).equals(words))
                .map(Entry::transfermarktId)
                .filter(Objects::nonNull)
                .reduce((first, second) -> second)
                .orElse(null);
        } catch (RuntimeException ex) {
            LOG.warn("Known coaches could not be read: " + ex.getMessage());

            return null;
        }
    }

    private List<Entry> stored() {
        String text = redis.opsForValue().get(keyPrefix + V1Keys.COACH_PAGES);

        return text == null ? List.of() : List.of(json.readValue(text, Entry[].class));
    }

    private List<Entry> entries() {
        List<Entry> known = List.of();
        try {
            known = stored();
            // Sayfaları aynı anda tek istek okur; diğerleri bilinen kayıtlarla devam eder.
            String checkedKey = keyPrefix + V1Keys.COACH_PAGES_CHECKED;
            if (!enabled || !Boolean.TRUE.equals(redis.opsForValue().setIfAbsent(checkedKey, "true", RETRY_INTERVAL))) {
                return known;
            }

            LocalDate today = LocalDate.now(clock.withZone(MatchProvider.ISTANBUL));
            List<CompletableFuture<List<Entry>>> requests = pageUrls.stream().map(url -> CompletableFuture.supplyAsync(() -> read(url, today))).toList();
            List<List<Entry>> pages = requests.stream().map(CompletableFuture::join).filter(Objects::nonNull).toList();
            known = merge(known, pages.stream().flatMap(List::stream).toList());
            if (!pages.isEmpty()) {
                redis.opsForValue().set(keyPrefix + V1Keys.COACH_PAGES, json.writeValueAsString(known), KEEP_FOR);
            }

            if (pages.size() == pageUrls.size()) {
                redis.opsForValue().set(checkedKey, "true", REFRESH_INTERVAL);
            }
        } catch (RuntimeException ex) {
            LOG.warn("Coach pages could not be processed; known coaches are used: " + ex.getMessage());
        }

        return known;
    }

    // Okunamayan ya da biçimi tanınmayan sayfa null (yakında yeniden denenir).
    private List<Entry> read(String url, LocalDate today) {
        try {
            List<Entry> entries = parse(rest.get().uri(url).retrieve().body(String.class), today);
            if (entries.stream().filter(entry -> entry.coach() != null).count() >= MIN_COACHES) {
                return entries;
            }

            LOG.warn("Coach page " + url + " has an unexpected format.");
        } catch (RuntimeException ex) {
            LOG.warn("Coach page " + url + " could not be read: " + ex.getMessage());
        }

        return null;
    }

    /**
     * Lig sayfasındaki güncel hocalar; "Görevinden alınan" tablosundaki kulübün güncel hocası yoksa görev boş sayılır.
     *
     * @param html Sayfanın HTML'i
     * @param today Bugün (görev süresinden başlangıç günü hesaplanır)
     * @return Kulüp başına bir kayıt
     */
    static List<Entry> parse(String html, LocalDate today) {
        String[] parts = REMOVED.split(html == null ? "" : html, 2);
        Map<String, Entry> entries = new LinkedHashMap<>();
        for (String row : rows(parts[0])) {
            Matcher coach = COACH.matcher(row);
            Matcher club = CLUB.matcher(row);
            if (coach.find() && club.find()) {
                String name = text(club.group(1));
                entries.putIfAbsent(name, new Entry(name, text(coach.group(2)), since(row, today), Integer.valueOf(coach.group(1)), today));
            }
        }

        // Görevinden alınanın satırında önce şu anki, sonra ayrıldığı kulüp yazar.
        for (String row : parts.length > 1 ? rows(parts[1]) : List.<String>of()) {
            List<MatchResult> clubs = CLUB.matcher(row).results().toList();
            if (clubs.size() >= 2) {
                String name = text(clubs.get(1).group(1));
                entries.putIfAbsent(name, new Entry(name, null, today, null, today));
            }
        }

        return List.copyOf(entries.values());
    }

    /**
     * Yeni okunanları bilinenlere ekler: hoca aynıysa kayıt kalır (görüldüğü gün yenilenir), değiştiyse yeni kayıt sona eklenir.
     *
     * @param known Bilinen kayıtlar
     * @param read Sayfalardan okunanlar
     * @return Birleşik kayıtlar (kulübün en yenisi en sonda)
     */
    static List<Entry> merge(List<Entry> known, List<Entry> read) {
        List<Entry> merged = new ArrayList<>(known);
        for (Entry entry : read) {
            int last = merged.size() - 1;
            while (last >= 0 && !merged.get(last).club().equals(entry.club())) {
                last--;
            }

            if (last >= 0 && Objects.equals(merged.get(last).coach(), entry.coach())) {
                Entry old = merged.get(last);
                merged.set(last, new Entry(old.club(), old.coach(), old.since(), old.transfermarktId(), entry.seen()));
            } else {
                merged.add(entry);
            }
        }

        return merged;
    }

    /**
     * Takımın o günkü kaydı.
     *
     * @param entries Kayıtlar
     * @param team API-Football takım adı
     * @param country Maçın ülkesi; Türkiye değilse (Avrupa kupaları) yalnızca birebir aynı ad eşleşir
     * @param day Maçın günü (İstanbul)
     * @return Kayıt; kulüp bulunamazsa ya da o gün için bilgi yoksa null
     */
    static Entry find(List<Entry> entries, String team, String country, LocalDate day) {
        String club = clubOf(entries.stream().map(Entry::club).distinct().toList(), team, TURKEY.equalsIgnoreCase(country));

        return entries.stream()
            .filter(entry -> entry.club().equals(club) && !entry.since().isAfter(day))
            .reduce((first, second) -> second)
            .filter(entry -> !day.isAfter(entry.seen().plusDays(SEEN_FOR_DAYS)))
            .orElse(null);
    }

    /**
     * Kulüp adı eşleştirme, sırayla: aynı sözcükler ("Beşiktaş JK" / "Besiktas"); "spor" eki dışında aynı ("Bodrum FK" / "Bodrumspor"); biri ötekinin parçası ("Çaykur Rizespor" / "Rizespor").
     * Bir adımda birden çok kulüp uyarsa eşleşme yok sayılır: yanlış hoca göstermektense öteki kaynaklara düşülür.
     */
    private static String clubOf(List<String> clubs, String team, boolean turkish) {
        Set<String> name = words(team);
        if (name.isEmpty()) {
            return null;
        }

        List<Predicate<Set<String>>> steps = turkish
            ? List.of(name::equals, words -> stems(words).equals(stems(name)), words -> isPart(words, name))
            : List.of(name::equals);
        for (Predicate<Set<String>> step : steps) {
            List<String> found = clubs.stream().filter(club -> step.test(words(club))).toList();
            if (!found.isEmpty()) {
                return found.size() == 1 ? found.get(0) : null;
            }
        }

        return null;
    }

    private static boolean isPart(Set<String> club, Set<String> team) {
        // Altyapı, ikinci takım ve kadın takımı A takımı değildir; "1922 Konyaspor" da Konyaspor değildir.
        if (team.stream().anyMatch(word -> SQUAD.matcher(word).matches() || (YEAR.matcher(word).matches() && !club.contains(word)))) {
            return false;
        }

        Set<String> common = new HashSet<>(club);
        common.retainAll(team);

        return common.size() == Math.min(club.size(), team.size())
            && common.stream().anyMatch(word -> word.length() > 3 && !Character.isDigit(word.charAt(0)));
    }

    // "24Erzincanspor" => "24", "erzincanspor".
    private static Set<String> words(String name) {
        return TeamMentions.tokens(DIGITS_BEFORE_LETTER.matcher(name).replaceAll("$1 ")).stream().filter(word -> !NOISE.contains(word)).collect(Collectors.toSet());
    }

    private static Set<String> stems(Collection<String> words) {
        return words.stream()
            .map(word -> word.length() > SPOR.length() + 2 && word.endsWith(SPOR) ? word.substring(0, word.length() - SPOR.length()) : word)
            .collect(Collectors.toSet());
    }

    // Tablo sayfanın sonundaki içerikten ayrılır; iç içe tablo </tr> içerdiği için satırlar başlangıçlarından bölünür.
    private static List<String> rows(String html) {
        return Stream.of(ROW.split(html)).skip(1).map(row -> row.split("</tbody>", 2)[0]).toList();
    }

    private static String text(String value) {
        return HtmlUtils.htmlUnescape(value).strip();
    }

    // "01 yıl 05 ay 22 gün" => bugünden o kadar önce.
    private static LocalDate since(String row, LocalDate today) {
        return today.minusYears(count(YEARS, row)).minusMonths(count(MONTHS, row)).minusDays(count(DAYS, row));
    }

    private static int count(Pattern unit, String row) {
        Matcher matcher = unit.matcher(row);

        return matcher.find() ? Integer.parseInt(matcher.group(1)) : 0;
    }
}

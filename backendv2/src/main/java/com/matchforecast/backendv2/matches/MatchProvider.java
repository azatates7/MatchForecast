package com.matchforecast.backendv2.matches;

import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.ZoneId;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashSet;
import java.util.List;
import java.util.Optional;
import java.util.Set;
import java.util.stream.Stream;

import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.config.ApiFootballProperties;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.stereotype.Service;

/**
 * Maç listesi ve tek maç; v1'deki ApiFootballOddsProvider.GetMatchesAsync / GetMatchAsync ve MatchDay ile aynı kurallar.
 * Sonuçlar Redis'te (V2Cache, "MatchForecastV2:" öneki) maç durumuna göre değişen sürelerle tutulur; böylece API-Football kotası korunur.
 * V1 ile önbellek paylaşılmaz (JSON biçimleri farklı); bu, iki API birlikte çalışırken liste isteklerinin en fazla iki katına çıkması demektir.
 */
@Service
public class MatchProvider {

    public static final ZoneId ISTANBUL = ZoneId.of("Europe/Istanbul");

    /**
     * Canlı ya da başlamak üzere olan maçlar 1 dakikada bir tazelenir.
     */
    static final Duration LIVE_CACHE_TTL = Duration.ofMinutes(1);

    /**
     * Gece yarısını geçen maçlar bugünün listesine bu saate kadar (İstanbul) eklenir.
     */
    static final int CARRY_OVER_UNTIL_HOUR = 6;

    private static final Log LOG = LogFactory.getLog(MatchProvider.class);

    private final ApiFootballClient client;
    private final V2Cache cache;
    private final ApiFootballProperties properties;
    private final Clock clock;

    /**
     * @param client API-Football istemcisi
     * @param cache V2 önbelleği
     * @param properties API-Football ayarları
     * @param clock Saat
     */
    public MatchProvider(ApiFootballClient client, V2Cache cache, ApiFootballProperties properties, Clock clock) {
        this.client = client;
        this.cache = cache;
        this.properties = properties;
        this.clock = clock;
    }

    /**
     * Günün oynanacak / oynanan maçları (bitmişler ve "NS"de takılı kalanlar hariç), başlama saatine göre.
     *
     * @param date Gün
     * @return Maçlar
     */
    public List<MatchSummary> getMatches(LocalDate date) {
        String key = "fixtures:" + date;
        Optional<MatchSummary[]> cached = cache.get(key, MatchSummary[].class);
        if (cached.isPresent()) {
            return Stream.of(cached.get()).map(match -> match.withKickoffIn(ISTANBUL)).toList();
        }

        OffsetDateTime now = now();
        List<MatchSummary> list = responseOf(client.fixturesByDate(date)).stream()
            .map(ApiFootballModels::toSummary)
            .filter(match -> !MatchStatus.isFinished(match.status()))
            .filter(match -> !MatchStatus.isStaleNotStarted(match.status(), match.kickoff(), now))
            .sorted(Comparator.comparing(MatchSummary::kickoff))
            .toList();

        // Süre maç maç hesaplanır, en kısası kullanılır: canlı ya da başlama saati gelmiş maç varsa 1 dk, yoksa en yakın başlama saatine kadar.
        Duration ttl = list.stream().map(match -> matchCacheTtl(match, now)).min(Comparator.naturalOrder()).orElse(cacheTtl());
        cache.set(key, list.toArray(MatchSummary[]::new), ttl);

        return list;
    }

    /**
     * Günün bütün maçları, önbelleksiz ve elenmeden (haftalık fikstür dosyası); v1'deki GetDayFixturesAsync.
     *
     * @param date Gün
     * @return Maçlar
     */
    public List<MatchSummary> dayFixtures(LocalDate date) {
        return responseOf(client.fixturesByDate(date)).stream().map(ApiFootballModels::toSummary).toList();
    }

    /**
     * Önbellekteki maç; API-Football'a gidilmez (anonim paylaşım önizlemesi kotayı harcamasın).
     *
     * @param fixtureId Maç numarası
     * @return Maç; önbellekte yoksa boş
     */
    public Optional<MatchSummary> cachedMatch(int fixtureId) {
        return cache.get("fixture:" + fixtureId, MatchSummary.class).map(match -> match.withKickoffIn(ISTANBUL));
    }

    /**
     * Maçın önbellekteki durumunu siler ("Yeniden analiz et").
     *
     * @param fixtureId Maç numarası
     */
    public void evict(int fixtureId) {
        cache.delete("fixture:" + fixtureId);
    }

    /**
     * Tek maçın güncel durumu (skor, dakika, ilk yarı).
     *
     * @param fixtureId Maç numarası
     * @return Maç; API-Football'da yoksa boş
     */
    public Optional<MatchSummary> getMatch(int fixtureId) {
        String key = "fixture:" + fixtureId;
        Optional<MatchSummary> cached = cache.get(key, MatchSummary.class);
        if (cached.isPresent()) {
            return cached.map(match -> match.withKickoffIn(ISTANBUL));
        }

        Optional<MatchSummary> match = responseOf(client.fixtureById(fixtureId)).stream().findFirst().map(ApiFootballModels::toSummary);
        match.ifPresent(found -> cache.set(key, found, matchCacheTtl(found, now())));

        return match;
    }

    /**
     * Günün listesi + dün akşam başlayıp hâlâ süren maçlar (önce, başlama saatine göre); v1'deki MatchDay.WithCarryOverAsync.
     * Yalnızca bugünün listesine ve gece CARRY_OVER_UNTIL_HOUR'a kadar eklenir; dünün listesi alınamazsa bugünün listesi değişmeden döner.
     *
     * @param date Gün
     * @return Maçlar
     */
    public List<MatchSummary> getMatchesWithCarryOver(LocalDate date) {
        List<MatchSummary> list = getMatches(date);
        OffsetDateTime now = now();
        if (!date.equals(now.toLocalDate()) || now.getHour() >= CARRY_OVER_UNTIL_HOUR) {
            return list;
        }

        List<MatchSummary> carried;
        try {
            carried = getMatches(date.minusDays(1)).stream().filter(match -> isCarriedOver(match, now)).toList();
        } catch (ApiFootballException ex) {
            LOG.warn("Yesterday's matches could not be loaded for carry-over: " + ex.getMessage());

            return list;
        }

        if (carried.isEmpty()) {
            return list;
        }

        Set<Integer> ids = new HashSet<>(list.stream().map(MatchSummary::id).toList());
        List<MatchSummary> result = new ArrayList<>(carried.stream().filter(match -> !ids.contains(match.id())).toList());
        result.addAll(list);

        return result;
    }

    /**
     * @param response Fikstür cevabı
     * @return Maçlar; cevapta liste yoksa boş liste
     */
    static List<ApiFootballModels.FixtureItem> responseOf(ApiFootballModels.FixturesResponse response) {
        return response.response() == null ? List.of() : response.response();
    }

    /**
     * İstanbul'a göre bugün; fikstürler de bu saat diliminde istenir.
     *
     * @return Bugün
     */
    public LocalDate today() {
        return now().toLocalDate();
    }

    /**
     * Önbellek süresi; v1'deki MatchCacheTtl ile aynı kural.
     * Bitmişse normal süre; canlıysa ya da başlama saati 1 dk içindeyse / geçmişse 1 dk; başlamadıysa başlama saatine kadar (en çok normal süre).
     *
     * @param match Maç
     * @param now Şu an
     * @return Süre
     */
    Duration matchCacheTtl(MatchSummary match, OffsetDateTime now) {
        if (MatchStatus.isFinished(match.status())) {
            return cacheTtl();
        }

        Duration untilKickoff = Duration.between(now, match.kickoff());
        if (MatchStatus.isLive(match.status()) || untilKickoff.compareTo(LIVE_CACHE_TTL) <= 0) {
            return LIVE_CACHE_TTL;
        }

        return untilKickoff.compareTo(cacheTtl()) < 0 ? untilKickoff : cacheTtl();
    }

    /**
     * Dünden devam eden maç: bitmemiş, başlama saati geçmiş ve "NS"de takılı kalmamış.
     *
     * @param match Maç
     * @param now Şu an
     * @return Bugünün listesine eklenecekse true
     */
    static boolean isCarriedOver(MatchSummary match, OffsetDateTime now) {
        return !MatchStatus.isFinished(match.status())
            && !match.kickoff().isAfter(now)
            && !MatchStatus.isStaleNotStarted(match.status(), match.kickoff(), now);
    }

    /**
     * @return Normal önbellek süresi
     */
    private Duration cacheTtl() {
        return Duration.ofMinutes(properties.cacheMinutes());
    }

    /**
     * @return İstanbul saatiyle şu an
     */
    private OffsetDateTime now() {
        return OffsetDateTime.now(clock.withZone(ISTANBUL));
    }
}
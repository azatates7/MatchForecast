package com.matchforecast.backendv2.forecasts;

import java.time.Duration;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Set;
import java.util.function.IntFunction;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.Text;
import com.matchforecast.backendv2.matches.MatchData.TeamLineup;
import com.matchforecast.backendv2.matches.MatchOverrideStore;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.stereotype.Component;
import tools.jackson.databind.json.JsonMapper;

/**
 * Ana sayfa "Günün öne çıkan maçları": popüler maçlardan tahmini hazır olanların maç sonucu olasılıkları; v1'deki MatchesController.GetFeatured.
 * AI çağrılmaz, günlük analiz hakkından düşmez. Tam tahmin büyük JSON olduğu için her maçın küçük özeti önbelleğe yazılır; tahmin yeniden üretilince silinir (evict).
 * Özet kaydı v1 ile ortaktır ("featured:v1:{id}", v1 önekiyle, PascalCase): v1 ya da v2 hangisi tahmini yeniden üretirse kaydı siler, ikisi de güncel olasılığı gösterir.
 * Popular ve yayıncı kanalı özete yazılmaz, okunurken eklenir (popüler takım listesi ve panelden girilen kanal değişince hemen geçerli).
 */
@Component
public class FeaturedOutcomes {

    // En fazla bu kadar maçın özeti okunur; popüler takımın maçları önce alınır, sınıra takılmasınlar.
    public static final int MAX_FEATURED = 60;

    private static final Log LOG = LogFactory.getLog(FeaturedOutcomes.class);
    private static final Duration CACHE_TTL = Duration.ofHours(12);

    private final StringRedisTemplate redis;
    private final JsonMapper json;
    private final MatchOverrideStore overrides;
    private final String keyPrefix;

    /**
     * Kart: hazır tahminin maç sonucu olasılıkları (%). Maç bilgisi (takımlar, saat, skor, lig) frontend'deki maç listesinden alınır.
     *
     * @param fixtureId Maç numarası
     * @param home Ev sahibi kazanır (%)
     * @param draw Beraberlik (%)
     * @param away Deplasman kazanır (%)
     * @param broadcast Türkiye'deki yayıncı kanal; bulunamadıysa null
     * @param importance Maç büyüklüğü puanı (FeaturedImportance; büyük olan önce gösterilir)
     * @param popular Maçta popüler takımlardan biri var; kartlarda büyüklükten önce gelir
     * @param withLineups Tahmin resmi 11'lerle üretildi
     * @param topPick Tahmin listesinin ilki; tahmin yoksa null
     * @param likelyScore En olası maç sonu skoru ("2-1"); eski kayıtta null
     */
    public record FeaturedOutcome(int fixtureId, int home, int draw, int away, String broadcast, int importance, boolean popular,
                                  boolean withLineups, FeaturedPick topPick, String likelyScore) {
    }

    /**
     * Maçın en olası tahmini.
     *
     * @param label Adı
     * @param confidence Olasılığı (%)
     */
    public record FeaturedPick(Text label, int confidence) {
    }

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param json JSON eşleyici
     * @param overrides Elle girilen yayıncı kanalları
     * @param redisInstanceName V1'in Redis öneki
     */
    public FeaturedOutcomes(StringRedisTemplate redis, JsonMapper json, MatchOverrideStore overrides,
                            @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName) {
        this.redis = redis;
        this.json = json;
        this.overrides = overrides;
        this.keyPrefix = redisInstanceName + "featured:v1:";
    }

    /**
     * Popüler maçların kartları. Önce özet kayıtları (tek seferde); yalnızca eksikler için tam tahmin okunur ve özeti yazılır.
     *
     * @param ids Popüler maçlar (PickedMatches)
     * @param popularTeamFixtures Popüler takımın oynadığı maçlar
     * @param stored Kayıtlı tahmin (önbellek, yoksa DB)
     * @return Tahmini hazır olan maçların kartları
     */
    public List<FeaturedOutcome> forPicked(List<Integer> ids, Set<Integer> popularTeamFixtures, IntFunction<Optional<Map<String, Object>>> stored) {
        List<Integer> top = top(ids, popularTeamFixtures);
        List<String> cached = cached(top);
        Map<Integer, String> broadcasts = overrides.broadcasts();
        List<FeaturedOutcome> outcomes = new ArrayList<>();
        for (int i = 0; i < top.size(); i++) {
            int id = top.get(i);
            FeaturedOutcome outcome = parseCached(cached.get(i));
            // Tahminsiz özet bu alan eklenmeden önce yazılmıştır; kayıttan bir kez yenilenir.
            if (outcome == null || outcome.topPick() == null) {
                FeaturedOutcome fresh = stored.apply(id).flatMap(forecast -> fromStored(id, forecast)).orElse(null);
                if (fresh != null) {
                    outcome = fresh;
                    put(fresh);
                }
            }

            if (outcome != null) {
                outcomes.add(present(outcome, popularTeamFixtures.contains(id), broadcasts.get(id)));
            }
        }

        return outcomes;
    }

    /**
     * Tahmin yeniden üretilince çağrılır: ana sayfa özeti yeni olasılıklarla yeniden oluşsun. Hata yutulur (loglanır).
     *
     * @param fixtureId Maç numarası
     */
    public void evict(int fixtureId) {
        try {
            redis.delete(keyPrefix + fixtureId);
        } catch (RuntimeException ex) {
            LOG.warn("Featured outcome cache of fixture " + fixtureId + " could not be removed.", ex);
        }
    }

    /**
     * @param ids Popüler maçlar
     * @param popularTeamFixtures Popüler takımın oynadığı maçlar
     * @return Popüler takımın maçları önde (kendi aralarında sıra korunur), en fazla MAX_FEATURED
     */
    static List<Integer> top(List<Integer> ids, Set<Integer> popularTeamFixtures) {
        return ids.stream()
            .sorted(Comparator.comparingInt(id -> popularTeamFixtures.contains(id) ? 0 : 1))
            .limit(MAX_FEATURED)
            .toList();
    }

    /**
     * Kayıtlı tahminden kart: olasılıklar, araştırmanın bulduğu kanal ve büyüklük puanı.
     *
     * @param fixtureId Maç numarası
     * @param forecast Kayıtlı tahmin
     * @return Kart; olasılık yoksa boş
     */
    static Optional<FeaturedOutcome> fromStored(int fixtureId, Map<String, Object> forecast) {
        if (!(forecast.get("outcomes") instanceof Map<?, ?> outcomes)
            || !(outcomes.get("home") instanceof Number home)
            || !(outcomes.get("draw") instanceof Number draw)
            || !(outcomes.get("away") instanceof Number away)) {
            return Optional.empty();
        }

        Map<?, ?> match = forecast.get("match") instanceof Map<?, ?> m ? m : Map.of();
        Map<?, ?> absences = forecast.get("absences") instanceof Map<?, ?> a ? a : Map.of();
        String broadcast = absences.get("broadcast") instanceof String b ? b : null;
        Integer interest = absences.get("globalInterest") instanceof Number n ? n.intValue() : null;
        int importance = FeaturedImportance.score(text(match.get("country")), text(match.get("league")), interest);

        return Optional.of(new FeaturedOutcome(fixtureId, home.intValue(), draw.intValue(), away.intValue(), broadcast, importance, false,
            withLineups(forecast), topPick(forecast), likelyScore(outcomes)));
    }

    private static boolean withLineups(Map<String, Object> forecast) {
        return !Boolean.TRUE.equals(forecast.get("lineupsAfterForecast")) && forecast.get("lineups") instanceof List<?> lineups
            && lineups.stream().anyMatch(item -> item instanceof Map<?, ?> lineup && TeamLineup.OFFICIAL.equals(lineup.get("kind")));
    }

    private static FeaturedPick topPick(Map<String, Object> forecast) {
        return forecast.get("predictions") instanceof List<?> predictions && !predictions.isEmpty() && predictions.get(0) instanceof Map<?, ?> top
            && top.get("label") instanceof Map<?, ?> label && top.get("confidence") instanceof Number confidence
            ? new FeaturedPick(new Text(text(label.get("tr")), text(label.get("en"))), confidence.intValue())
            : null;
    }

    private static String likelyScore(Map<?, ?> outcomes) {
        return outcomes.get("likelyScores") instanceof List<?> scores && !scores.isEmpty() && scores.get(0) instanceof Map<?, ?> score
            && score.get("home") instanceof Number home && score.get("away") instanceof Number away
            ? home.intValue() + "-" + away.intValue()
            : null;
    }

    /**
     * Okunurken eklenenler: popüler işareti ve kanal. Panelden elle girilen kanal önce (BroadcasterName biçimi); yoksa araştırmanın bulduğu (Precise; numaralı kanalın yanındaki numarasız marka atılır).
     *
     * @param outcome Özet
     * @param popular Popüler takımın maçı mı
     * @param manual Elle girilen kanal; yoksa null
     * @return Yanıttaki kart
     */
    static FeaturedOutcome present(FeaturedOutcome outcome, boolean popular, String manual) {
        String broadcast = manual != null ? Broadcasters.name(manual) : Broadcasters.precise(outcome.broadcast());

        return new FeaturedOutcome(outcome.fixtureId(), outcome.home(), outcome.draw(), outcome.away(), broadcast, outcome.importance(), popular,
            outcome.withLineups(), outcome.topPick(), outcome.likelyScore());
    }

    /**
     * @param text Önbellekteki özet (v1 biçimi, PascalCase); yoksa null
     * @return Özet; yoksa ya da okunamazsa null
     */
    FeaturedOutcome parseCached(String text) {
        if (text == null) {
            return null;
        }

        try {
            Map<?, ?> map = json.readValue(text, Map.class);
            if (map.get("FixtureId") instanceof Number id && map.get("Home") instanceof Number home && map.get("Draw") instanceof Number draw
                && map.get("Away") instanceof Number away) {
                int importance = map.get("Importance") instanceof Number n ? n.intValue() : 0;

                return new FeaturedOutcome(id.intValue(), home.intValue(), draw.intValue(), away.intValue(), text(map.get("Broadcast")), importance, false,
                    Boolean.TRUE.equals(map.get("WithLineups")), cachedPick(map.get("TopPick")), text(map.get("LikelyScore")));
            }
        } catch (RuntimeException ex) {
            LOG.warn("Featured outcome cache entry could not be read: " + ex.getMessage());
        }

        return null;
    }

    private static FeaturedPick cachedPick(Object value) {
        return value instanceof Map<?, ?> pick && pick.get("Label") instanceof Map<?, ?> label && pick.get("Confidence") instanceof Number confidence
            ? new FeaturedPick(new Text(text(label.get("Tr")), text(label.get("En"))), confidence.intValue())
            : null;
    }

    /**
     * @param outcome Özet (v1'in okuyabileceği biçimde, PascalCase yazılır)
     */
    private void put(FeaturedOutcome outcome) {
        try {
            Map<String, Object> map = new HashMap<>();
            map.put("FixtureId", outcome.fixtureId());
            map.put("Home", outcome.home());
            map.put("Draw", outcome.draw());
            map.put("Away", outcome.away());
            map.put("Broadcast", outcome.broadcast());
            map.put("Importance", outcome.importance());
            map.put("Popular", false);
            map.put("WithLineups", outcome.withLineups());
            map.put("LikelyScore", outcome.likelyScore());
            if (outcome.topPick() != null) {
                Text label = outcome.topPick().label();
                Map<String, Object> names = new HashMap<>();
                names.put("Tr", label.tr());
                names.put("En", label.en());
                map.put("TopPick", Map.of("Label", names, "Confidence", outcome.topPick().confidence()));
            }

            redis.opsForValue().set(keyPrefix + outcome.fixtureId(), json.writeValueAsString(map), CACHE_TTL);
        } catch (RuntimeException ex) {
            LOG.warn("Featured outcome of fixture " + outcome.fixtureId() + " could not be cached.", ex);
        }
    }

    /**
     * @param ids Maçlar
     * @return Maçlarla aynı sırada özet kayıtları (eksikse null); Redis'e ulaşılamazsa hepsi null (fail-open)
     */
    private List<String> cached(List<Integer> ids) {
        if (ids.isEmpty()) {
            return List.of();
        }

        try {
            List<String> values = redis.opsForValue().multiGet(ids.stream().map(id -> keyPrefix + id).toList());
            if (values != null && values.size() == ids.size()) {
                return values;
            }
        } catch (RuntimeException ex) {
            LOG.warn("Featured outcomes could not be read from cache.", ex);
        }

        return Collections.nCopies(ids.size(), null);
    }

    /**
     * @param value JSON değeri
     * @return Metinse kendisi, değilse null
     */
    private static String text(Object value) {
        return value instanceof String s ? s : null;
    }
}
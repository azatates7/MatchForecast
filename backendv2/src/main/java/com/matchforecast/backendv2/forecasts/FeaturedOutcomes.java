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

import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.matches.BroadcastPages;
import com.matchforecast.backendv2.matches.MatchOverrideStore;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.FeaturedOutcome;
import com.matchforecast.backendv2.models.common.forecast.FeaturedPick;
import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import com.matchforecast.backendv2.models.common.forecast.OutcomeProbabilities;
import com.matchforecast.backendv2.models.common.forecast.Prediction;
import com.matchforecast.backendv2.models.common.forecast.ScoreChance;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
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
    private final BroadcastPages broadcastPages;
    private final String keyPrefix;

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param json JSON eşleyici
     * @param overrides Elle girilen yayıncı kanalları
     * @param broadcastPages Yayıncıların kendi sayfalarındaki kanallar
     * @param redisInstanceName V1'in Redis öneki
     */
    public FeaturedOutcomes(StringRedisTemplate redis, JsonMapper json, MatchOverrideStore overrides, BroadcastPages broadcastPages,
                            @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName) {
        this.redis = redis;
        this.json = json;
        this.overrides = overrides;
        this.broadcastPages = broadcastPages;
        this.keyPrefix = redisInstanceName + V1Keys.FEATURED_OUTCOME;
    }

    /**
     * Popüler maçların kartları. Önce özet kayıtları (tek seferde); yalnızca eksikler için tam tahmin okunur ve özeti yazılır.
     *
     * @param ids Popüler maçlar (PickedMatches)
     * @param popularTeamFixtures Popüler takımın oynadığı maçlar
     * @param stored Kayıtlı tahmin (önbellek, yoksa DB)
     * @return Tahmini hazır olan maçların kartları
     */
    public List<FeaturedOutcome> forPicked(List<Integer> ids, Set<Integer> popularTeamFixtures, IntFunction<Optional<ForecastResult>> stored) {
        List<Integer> top = top(ids, popularTeamFixtures);
        List<String> cached = cached(top);
        // Elle girilen kanal, yayıncının sayfasındakinin yerine geçer.
        Map<Integer, String> broadcasts = new HashMap<>(broadcastPages.broadcasts());
        broadcasts.putAll(overrides.broadcasts());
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
    static Optional<FeaturedOutcome> fromStored(int fixtureId, ForecastResult forecast) {
        OutcomeProbabilities outcomes = forecast.outcomes();
        if (outcomes == null) {
            return Optional.empty();
        }

        MatchSummary match = forecast.match();
        AbsenceReport absences = forecast.absences();
        int importance = FeaturedImportance.score(match == null ? null : match.country(), match == null ? null : match.league(),
            absences == null ? null : absences.globalInterest());

        return Optional.of(new FeaturedOutcome(fixtureId, outcomes.home(), outcomes.draw(), outcomes.away(), absences == null ? null : absences.broadcast(),
            importance, false, withLineups(forecast), topPick(forecast), likelyScore(outcomes)));
    }

    private static boolean withLineups(ForecastResult forecast) {
        return !forecast.lineupsAfterForecast() && forecast.lineups() != null
            && forecast.lineups().stream().anyMatch(lineup -> TeamLineup.OFFICIAL.equals(lineup.kind()));
    }

    private static FeaturedPick topPick(ForecastResult forecast) {
        List<Prediction> predictions = forecast.predictions();

        return predictions == null || predictions.isEmpty() || predictions.get(0).label() == null ? null
            : new FeaturedPick(predictions.get(0).label(), predictions.get(0).confidence());
    }

    private static String likelyScore(OutcomeProbabilities outcomes) {
        List<ScoreChance> scores = outcomes.likelyScores();

        return scores == null || scores.isEmpty() ? null : scores.get(0).home() + "-" + scores.get(0).away();
    }

    /**
     * Okunurken eklenenler: popüler işareti ve kanal. Panelden elle girilen ya da yayıncının sayfasındaki kanal önce (BroadcasterName biçimi); yoksa araştırmanın bulduğu (Precise; numaralı kanalın yanındaki numarasız marka atılır).
     *
     * @param outcome Özet
     * @param popular Popüler takımın maçı mı
     * @param manual Elle girilen ya da yayıncının sayfasındaki kanal; yoksa null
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
            ? new FeaturedPick(new LocalizedText(text(label.get("Tr")), text(label.get("En"))), confidence.intValue())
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
                LocalizedText label = outcome.topPick().label();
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
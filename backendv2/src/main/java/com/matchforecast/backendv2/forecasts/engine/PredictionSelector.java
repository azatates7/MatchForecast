package com.matchforecast.backendv2.forecasts.engine;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.stream.Stream;

import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.ForecastCatalog.CatalogOption;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.Prediction;

/**
 * Katalogdaki seçeneklerden tahmin listesini seçer; v1'deki PredictionSelector ile aynı kurallar, sonuç deterministiktir.
 * 1. Olasılığı hesaplanabilen tüm seçenekler yüzdeye çevrilir; kalibrasyon varsa yüzde geçmiş isabete göre düzeltilir.
 * 2. Önce olasılık bandındaki seçenekler, yüksek olasılıktan düşüğe doğru alınır (eşitlikte katalog sırası).
 * 3. Yetmezse banda en yakın olanlarla tamamlanır; grubun alt sınırının altındakiler hiç alınmaz (minShownProbability; karşılıklı golde bttsMinProbability, ayrıca groupMinProbability).
 * 4. Her gruptan en fazla bir seçenek alınır.
 * 5. Sonuç olasılığa göre azalan sıralanır.
 */
public final class PredictionSelector {

    private record Candidate(CatalogOption option, int index, int percent, int raw) {
    }

    private PredictionSelector() {
    }

    /**
     * Tahmin listesini seçer.
     *
     * @param projection Projeksiyon
     * @param options Tahmin ayarları
     * @param calibration Geçmiş isabete göre düzeltme; null ise düzeltilmez
     * @return Seçenekler (sıra 1'den başlar)
     */
    public static List<Prediction> select(MatchProjection projection, ForecastProperties options, ForecastCalibration calibration) {
        List<Candidate> candidates = new ArrayList<>();
        for (int i = 0; i < ForecastCatalog.OPTIONS.size(); i++) {
            CatalogOption option = ForecastCatalog.OPTIONS.get(i);
            Double probability = option.probability().apply(projection);
            if (probability == null) {
                continue;
            }

            int raw = PoissonMath.toPercent(probability);
            int percent = calibration == null ? raw : calibration.apply(option.market(), raw);
            if (percent >= minimum(option.group(), options)) {
                candidates.add(new Candidate(option, i, percent, raw));
            }
        }

        candidates.sort(Comparator.comparingInt(Candidate::percent).reversed().thenComparingInt(Candidate::index));

        List<Candidate> ordered = Stream.concat(
                candidates.stream().filter(c -> inBand(c.percent(), options)),
                candidates.stream().filter(c -> !inBand(c.percent(), options)).sorted(Comparator.comparingInt(c -> distanceToBand(c.percent(), options))))
            .toList();

        List<Candidate> chosen = new ArrayList<>();
        Set<String> usedGroups = new HashSet<>();
        for (Candidate candidate : ordered) {
            if (chosen.size() == options.predictionCount()) {
                break;
            }

            if (usedGroups.add(candidate.option().group())) {
                chosen.add(candidate);
            }
        }

        chosen.sort(Comparator.comparingInt(Candidate::percent).reversed());

        List<Prediction> predictions = new ArrayList<>();
        for (int i = 0; i < chosen.size(); i++) {
            Candidate candidate = chosen.get(i);
            LocalizedText[] reasons = candidate.option().reasonFrom().stream()
                .map(metric -> projection.reasons().getOrDefault(metric, LocalizedText.EMPTY))
                .toArray(LocalizedText[]::new);
            predictions.add(new Prediction(i + 1, candidate.option().label(), candidate.option().market(), candidate.option().selection(),
                candidate.percent(), ProjectionBuilder.join(reasons), calibration == null ? null : candidate.raw()));
        }

        return predictions;
    }

    // Grubun kesin alt sınırı (%): genel sınır, karşılıklı golün sınırı ve gruba özel sınırın en büyüğü.
    private static int minimum(String group, ForecastProperties options) {
        int minimum = options.minShownProbability();
        if (ForecastCatalog.BOTH_TEAMS_SCORE_GROUP.equals(group)) {
            minimum = Math.max(minimum, options.bttsMinProbability());
        }

        return Math.max(minimum, options.groupMinProbability().getOrDefault(group, minimum));
    }

    private static boolean inBand(int percent, ForecastProperties options) {
        return percent >= options.minPickProbability() && percent <= options.maxPickProbability();
    }

    private static int distanceToBand(int percent, ForecastProperties options) {
        if (percent < options.minPickProbability()) {
            return options.minPickProbability() - percent;
        } else if (percent > options.maxPickProbability()) {
            return percent - options.maxPickProbability();
        }

        return 0;
    }
}
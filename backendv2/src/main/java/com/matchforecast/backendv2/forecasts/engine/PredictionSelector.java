package com.matchforecast.backendv2.forecasts.engine;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.stream.Stream;

import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.ForecastCatalog.CatalogOption;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.Prediction;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.Text;

/**
 * Katalogdaki seçeneklerden tahmin listesini seçer; v1'deki PredictionSelector ile aynı kurallar, sonuç deterministiktir.
 * 1. Olasılığı hesaplanabilen tüm seçenekler yüzdeye çevrilir.
 * 2. Önce olasılık bandındaki seçenekler, yüksek olasılıktan düşüğe doğru alınır (eşitlikte katalog sırası).
 * 3. Yetmezse banda en yakın olanlarla tamamlanır; minShownProbability altındakiler hiç alınmaz, karşılıklı gol için alt sınır bttsMinProbability'dir.
 * 4. Her gruptan en fazla bir seçenek alınır.
 * 5. Sonuç olasılığa göre azalan sıralanır.
 */
public final class PredictionSelector {

    private record Candidate(CatalogOption option, int index, int percent) {
    }

    private PredictionSelector() {
    }

    /**
     * Tahmin listesini seçer.
     *
     * @param projection Projeksiyon
     * @param options Tahmin ayarları
     * @return Seçenekler (sıra 1'den başlar)
     */
    public static List<Prediction> select(MatchProjection projection, ForecastProperties options) {
        List<Candidate> candidates = new ArrayList<>();
        for (int i = 0; i < ForecastCatalog.OPTIONS.size(); i++) {
            CatalogOption option = ForecastCatalog.OPTIONS.get(i);
            Double probability = option.probability().apply(projection);
            if (probability == null) {
                continue;
            }

            int percent = PoissonMath.toPercent(probability);
            boolean bothTeamsScore = ForecastCatalog.BOTH_TEAMS_SCORE_GROUP.equals(option.group());
            if (percent >= options.minShownProbability() && (!bothTeamsScore || percent >= options.bttsMinProbability())) {
                candidates.add(new Candidate(option, i, percent));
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
            Text[] reasons = candidate.option().reasonFrom().stream()
                .map(metric -> projection.reasons().getOrDefault(metric, Text.EMPTY))
                .toArray(Text[]::new);
            predictions.add(new Prediction(i + 1, candidate.option().label(), candidate.option().market(), candidate.option().selection(),
                candidate.percent(), ProjectionBuilder.join(reasons)));
        }

        return predictions;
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
package com.matchforecast.backendv2.forecasts.engine;

import java.util.ArrayList;
import java.util.List;
import java.util.function.IntBinaryOperator;
import java.util.function.ToIntFunction;

import com.matchforecast.backendv2.models.common.forecast.MatchInsights;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.ForecastRange;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.OutcomePercents;

/**
 * 1 / X / 2 olasılıklarının belirsizlik aralığı (yaklaşık %80): gol beklentileri hata payı kadar iki yöne kaydırılıp olasılıklar yeniden hesaplanır; v1'deki ForecastRanges.
 * Temel hata payı ölçüldü (takım başına yaklaşık %8, modelin payıyla 0,10); bilgi eksikse eklenen paylar ölçülmüş değil, temkinli tahmindir.
 */
public final class ForecastRanges {

    public static final String NO_OFFICIAL_LINEUP = "NoOfficialLineup";
    public static final String CUP_ESTIMATE = "CupEstimate";
    public static final String NO_SEASON_DATA = "NoSeasonData";

    private static final double BASE_ERROR = 0.10;
    // %80 aralık: normal dağılımda 1,28 standart sapma; hata iki takıma eşit paylaştırılır.
    private static final double SHIFT = 1.28 / 1.4142;

    private ForecastRanges() {
    }

    /**
     * Olasılıkların aralığı.
     *
     * @param home Ev sahibinin gol beklentisi
     * @param away Deplasman takımının gol beklentisi
     * @param rho Skor tablosu düzeltmesi
     * @param source Veriye dayalı beklentinin kaynağı (GoalBaseline.source); hesaplanamadıysa null
     * @param officialLineups İki takımın resmi 11'i açıklandı mı
     * @return Aralık ve onu genişleten nedenler
     */
    public static ForecastRange of(double home, double away, double rho, String source, boolean officialLineups) {
        List<String> reasons = new ArrayList<>();
        double error = BASE_ERROR;
        if (!officialLineups) {
            reasons.add(NO_OFFICIAL_LINEUP);
            error += 0.04;
        }

        if (source == null) {
            reasons.add(NO_SEASON_DATA);
            error += 0.12;
        } else if (GoalBaseline.CUP.equals(source)) {
            reasons.add(CUP_ESTIMATE);
            error += 0.06;
        }

        double up = Math.exp(error * SHIFT);
        List<OutcomePercents> all = List.of(PlayerImpacts.percents(home * up, away / up, rho), PlayerImpacts.percents(home / up, away * up, rho),
            PlayerImpacts.percents(home * up, away * up, rho), PlayerImpacts.percents(home / up, away / up, rho), PlayerImpacts.percents(home, away, rho));

        return new ForecastRange(edge(all, Math::min), edge(all, Math::max),
            error <= 0.11 ? MatchInsights.LOW : error <= 0.17 ? MatchInsights.MEDIUM : MatchInsights.HIGH, reasons);
    }

    private static OutcomePercents edge(List<OutcomePercents> all, IntBinaryOperator pick) {
        return new OutcomePercents(edge(all, OutcomePercents::home, pick), edge(all, OutcomePercents::draw, pick), edge(all, OutcomePercents::away, pick));
    }

    private static int edge(List<OutcomePercents> all, ToIntFunction<OutcomePercents> value, IntBinaryOperator pick) {
        return all.stream().mapToInt(value).reduce(pick).orElse(0);
    }
}

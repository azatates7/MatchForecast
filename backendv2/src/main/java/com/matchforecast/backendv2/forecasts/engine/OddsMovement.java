package com.matchforecast.backendv2.forecasts.engine;

import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.MarketComparison;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.MarketLine;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.OddsMove;

/**
 * Oran hareketi: maç öncesi yenilemede güncel ortalama oran önceki tahminin oranıyla karşılaştırılır; v1'deki OddsMovement ile aynı kurallar.
 * - İlk oran korunur: önceki tahminde zaten hareket varsa onun from / fromAt değeri taşınır.
 * - Değişim MIN_CHANGE'den küçükse satır yazılmaz; hiç değişen yoksa movement null kalır.
 */
public final class OddsMovement {

    public static final double MIN_CHANGE = 0.02;

    private OddsMovement() {
    }

    /**
     * @param current Güncel karşılaştırma; null olabilir
     * @param previous Önceki tahminin karşılaştırması; null olabilir
     * @param previousAt Önceki tahminin üretildiği an
     * @return Hareketleri eklenmiş karşılaştırma; hareket yoksa güncel karşılaştırmanın kendisi
     */
    public static MarketComparison apply(MarketComparison current, MarketComparison previous, OffsetDateTime previousAt) {
        if (current == null || previous == null || previous.lines() == null) {
            return current;
        }

        List<OddsMove> moves = new ArrayList<>();
        for (MarketLine line : current.lines()) {
            MarketLine before = previous.lines().stream().filter(l -> line.key().equals(l.key())).findFirst().orElse(null);
            if (before == null) {
                continue;
            }

            OddsMove start = previous.movement() == null ? null
                : previous.movement().stream().filter(move -> line.key().equals(move.key())).findFirst().orElse(null);
            double from = start == null ? before.averageOdd() : start.from();
            OffsetDateTime fromAt = start == null ? previousAt : start.fromAt();
            if (Math.abs(line.averageOdd() - from) >= MIN_CHANGE) {
                moves.add(new OddsMove(line.key(), from, line.averageOdd(), fromAt));
            }
        }

        return moves.isEmpty() ? current : current.withMovement(moves);
    }
}

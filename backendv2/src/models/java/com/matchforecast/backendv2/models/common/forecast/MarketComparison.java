package com.matchforecast.backendv2.models.common.forecast;

import java.util.List;

/**
 * Model ile bahis piyasasının karşılaştırması; tahmin seçimini değiştirmez.
 *
 * @param bookmakers Oranı alınan bahis şirketi sayısı
 * @param marketWeightPercent Harmandaki piyasa payı (%)
 * @param lines Satırlar
 * @param movement Maç öncesi yenilemede değişen oranlar (OddsMovement); yoksa null
 */
public record MarketComparison(int bookmakers, int marketWeightPercent, List<MarketLine> lines, List<OddsMove> movement) {

    /**
     * @param moves Oran hareketleri
     * @return Hareketleri değiştirilmiş kopya
     */
    public MarketComparison withMovement(List<OddsMove> moves) {
        return new MarketComparison(bookmakers, marketWeightPercent, lines, moves);
    }
}

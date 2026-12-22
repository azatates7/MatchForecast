package com.matchforecast.backendv2.models.common.match;

/**
 * Seçeneğin piyasa fiyatı (bahis şirketlerinin ortalaması; v1'deki MarketPrice).
 *
 * @param probability Marjı çıkarılmış olasılık (0-1)
 * @param averageOdd Ortalama oran
 */
public record MarketPrice(double probability, double averageOdd) {
}

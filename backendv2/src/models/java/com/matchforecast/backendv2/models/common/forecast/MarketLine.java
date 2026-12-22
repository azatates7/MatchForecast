package com.matchforecast.backendv2.models.common.forecast;

/**
 * @param key home, draw, away, over25, bttsYes, fhHome, fhDraw, fhAway
 * @param model Modelin olasılığı (%)
 * @param market Piyasa olasılığı (%); marjı çıkarılmış, şirketlerin ortalaması
 * @param blended Ağırlıklı ortalama (%)
 * @param averageOdd Şirketlerin ortalama oranı
 */
public record MarketLine(String key, int model, int market, int blended, double averageOdd) {
}

package com.matchforecast.backendv2.config;

import org.springframework.boot.context.properties.ConfigurationProperties;

/**
 * Tahmin üretim ayarları (matchforecast.forecast.*), v1'deki Forecast:* değerleri; aynı ortam değişkenleriyle (Forecast__*) ayarlanır.
 * Ayrıntılı açıklamalar v1'deki ForecastOptions'ta; v2 aynı kuralları uygular.
 *
 * @param predictionCount Listelenecek tahmin sayısı
 * @param minPickProbability Öncelikli bandın alt sınırı (%)
 * @param maxPickProbability Öncelikli bandın üst sınırı (%)
 * @param minShownProbability Kesin alt sınır (%); altındaki seçenek hiç listelenmez
 * @param bttsMinProbability Karşılıklı gol için ayrı alt sınır (%)
 * @param dixonColesRho Skor tablosu düzeltmesi (-0,2 ile 0 arası); 0 = bağımsız Poisson
 * @param cornersDispersion Korner için negatif binom parametresi; 0 = Poisson
 * @param yellowCardsDispersion Sarı kart için negatif binom parametresi; 0 = Poisson
 * @param marketComparison Bahis oranlarıyla karşılaştırma açık mı
 * @param marketWeight Harmandaki piyasa payı (0-1)
 * @param maxTeamGoals Takım gol beklentisi üst sınırı
 * @param maxFirstHalfGoals İlk yarı gol beklentisi üst sınırı
 * @param maxCorners Korner beklentisi üst sınırı
 * @param maxYellowCards Sarı kart beklentisi üst sınırı
 * @param maxRedCards Kırmızı kart beklentisi üst sınırı
 * @param maxPenalties Penaltı beklentisi üst sınırı
 */
@ConfigurationProperties("matchforecast.forecast")
public record ForecastProperties(int predictionCount, int minPickProbability, int maxPickProbability, int minShownProbability,
                                 int bttsMinProbability, double dixonColesRho, double cornersDispersion, double yellowCardsDispersion,
                                 boolean marketComparison, double marketWeight, double maxTeamGoals, double maxFirstHalfGoals,
                                 double maxCorners, double maxYellowCards, double maxRedCards, double maxPenalties) {
}
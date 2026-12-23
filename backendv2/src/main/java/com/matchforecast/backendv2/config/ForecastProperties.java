package com.matchforecast.backendv2.config;

import java.util.Map;
import java.util.stream.DoubleStream;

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
 * @param groupMinProbability Tahmin grubuna özel alt sınırlar (%); boşsa genel sınır geçerli
 * @param calibration Geçmiş isabete göre olasılık düzeltmesi açık mı
 * @param calibrationDays Kalibrasyonun baktığı gün sayısı
 * @param calibrationMinSamples Bir aralığın düzeltilmesi için gereken en az tahmin
 * @param calibrationStrength Düzeltmenin yumuşatma gücü; büyüdükçe az örnekte düzeltme küçülür
 * @param calibrationMaxShift En fazla düzeltme (puan)
 * @param calibrationRefreshHours Tablonun yeniden kurulma aralığı (saat)
 * @param goalBaseline Puan durumundan hesaplanan gol beklentisi açık mı
 * @param goalBaselineMaxDeviation Modelin bu beklentiden en fazla sapma oranı (0,2 = %20)
 * @param goalBaselineShrinkMatches Az maçlı takımı lig ortalamasına çekme gücü (maç)
 * @param goalBaselineMinLeagueMatches Ligde oynanmış olması gereken en az maç
 * @param seasonRatings Beklenti ligin maç maç verisinden mi hesaplanır (SeasonRatings); kapalıysa yalnızca puan durumundan
 * @param goalBaselineHalfLifeDays Maçın ağırlığının yarıya indiği gün
 * @param goalBaselineXgWeight Gol yerine xG'nin payı (0-1)
 * @param goalBaselineEloWeight Rakip gücünün (Elo) payı (0-1)
 * @param goalBaselineCupMaxDeviation Kupa / Avrupa maçında modelin sapma payı (hesap daha kaba)
 * @param statsShrinkMatches Korner, sarı kart ve ilk yarı golünde takım ortalamasını lig ortalamasına çekme gücü (maç)
 * @param statsMaxDeviation Korner, sarı kart ve ilk yarı golünde modelin en fazla sapma oranı
 * @param absenceWeight Kesin eksiklerin gol + asist payının ne kadarı takımın gol beklentisinden düşer
 * @param keeperAbsenceWeight Düzenli kaleci yoksa rakibin gol beklentisi bu kadar artar
 * @param defenceAbsenceWeight Savunmanın tamamı eksikse rakibin gol beklentisinin artışı; eksik kısmı kadar uygulanır
 * @param lineupWeight Resmi 11'in gol + asist payındaki farkın ne kadarı beklentiye yansır; 0 = kapalı
 * @param headToHeadWeight Aynı ligdeki son 5 karşılaşmanın ağırlığı; 0 = kapalı
 * @param derbyCardFactor Büyük rekabette sarı kart beklentisinin artışı; 0 = kapalı
 * @param secondLegWeight İki maçlı UEFA eşleşmesinin rövanşında ilk maçta geride kalan takımın gol beklentisinin artışı; 0 = kapalı
 * @param recentXg Form satırında son maçların xG ortalaması açık mı
 * @param dixonColesRho Skor tablosu düzeltmesi (-0,2 ile 0 arası); 0 = bağımsız Poisson
 * @param cornersDispersion Korner için negatif binom parametresi; 0 = Poisson
 * @param yellowCardsDispersion Sarı kart için negatif binom parametresi; 0 = Poisson
 * @param marketComparison Bahis oranlarıyla karşılaştırma açık mı
 * @param marketWeight Karşılaştırma tablosunda ve ilk yarı sonucunda piyasa payı (0-1)
 * @param resultMarketWeight Maç sonu gol beklentisinde piyasa payı (0-1); 0 = kapalı
 * @param maxTeamGoals Takım gol beklentisi üst sınırı
 * @param maxFirstHalfGoals İlk yarı gol beklentisi üst sınırı
 * @param maxCorners Korner beklentisi üst sınırı
 * @param maxYellowCards Sarı kart beklentisi üst sınırı
 * @param maxRedCards Kırmızı kart beklentisi üst sınırı
 * @param maxPenalties Penaltı beklentisi üst sınırı
 */
@ConfigurationProperties("matchforecast.forecast")
public record ForecastProperties(int predictionCount, int minPickProbability, int maxPickProbability, int minShownProbability,
                                 int bttsMinProbability, Map<String, Integer> groupMinProbability, boolean calibration, int calibrationDays,
                                 int calibrationMinSamples, double calibrationStrength, double calibrationMaxShift, int calibrationRefreshHours,
                                 boolean goalBaseline, double goalBaselineMaxDeviation, double goalBaselineShrinkMatches,
                                 int goalBaselineMinLeagueMatches, boolean seasonRatings, double goalBaselineHalfLifeDays,
                                 double goalBaselineXgWeight, double goalBaselineEloWeight, double goalBaselineCupMaxDeviation,
                                 double statsShrinkMatches, double statsMaxDeviation, double absenceWeight, double keeperAbsenceWeight,
                                 double defenceAbsenceWeight, double lineupWeight, double headToHeadWeight, double derbyCardFactor,
                                 double secondLegWeight,
                                 boolean recentXg, double dixonColesRho,
                                 double cornersDispersion, double yellowCardsDispersion,
                                 boolean marketComparison, double marketWeight, double resultMarketWeight, double maxTeamGoals,
                                 double maxFirstHalfGoals,
                                 double maxCorners, double maxYellowCards, double maxRedCards, double maxPenalties) {

    /**
     * Gruba özel sınır girilmediyse boş tablo kullanılır; oranlar v1'deki gibi açılışta denetlenir.
     */
    public ForecastProperties {
        groupMinProbability = groupMinProbability == null ? Map.of() : Map.copyOf(groupMinProbability);
        if (DoubleStream.of(resultMarketWeight, goalBaselineXgWeight, goalBaselineEloWeight, goalBaselineCupMaxDeviation, statsMaxDeviation, absenceWeight,
                keeperAbsenceWeight, defenceAbsenceWeight, lineupWeight, headToHeadWeight, derbyCardFactor, secondLegWeight)
            .anyMatch(value -> !(value >= 0 && value <= 1))) {
            throw new IllegalArgumentException("Forecast:ResultMarketWeight, GoalBaselineXgWeight, GoalBaselineEloWeight, GoalBaselineCupMaxDeviation, "
                + "StatsMaxDeviation, AbsenceWeight, KeeperAbsenceWeight, DefenceAbsenceWeight, LineupWeight, HeadToHeadWeight, "
                + "DerbyCardFactor ve SecondLegWeight 0 ile 1 arasında olmalı.");
        }

        if (!(goalBaselineHalfLifeDays > 0) || !(statsShrinkMatches >= 0)) {
            throw new IllegalArgumentException("Forecast:GoalBaselineHalfLifeDays 0'dan büyük, StatsShrinkMatches 0 ya da büyük olmalı.");
        }
    }
}
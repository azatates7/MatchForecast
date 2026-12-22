package com.matchforecast.backendv2.forecasts.engine;

import java.math.BigDecimal;
import java.time.OffsetDateTime;
import java.util.List;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;

/**
 * Tahmin hesaplarının kayıtları; v1'deki MatchForecast.Models tipleriyle aynı alanlar.
 * Alan adları forecasts.result_json'daki camelCase adlarla birebir aynıdır, böylece v2'nin ürettiği tahmin v1 ekranlarında da okunur.
 */
public final class ForecastModels {

    private ForecastModels() {
    }

    /**
     * Tahmin edilen maç istatistiği; JSON'da ad olarak yazılır ("TotalGoals").
     * SecondHalfGoals modelden istenmez, toplamdan ilk yarı çıkarılarak hesaplanır.
     */
    public enum StatMetric {
        HomeGoals,
        AwayGoals,
        TotalGoals,
        FirstHalfGoals,
        Corners,
        YellowCards,
        RedCards,
        SecondHalfGoals,
        Penalties
    }

    /**
     * İki dilli metin ({ "tr": "...", "en": "..." }); frontend seçili dile göre alanı seçer.
     *
     * @param tr Türkçe
     * @param en İngilizce
     */
    public record Text(String tr, String en) {

        public static final Text EMPTY = new Text("", "");

        /**
         * Boş olan dil diğeriyle doldurulur (model İngilizce alanı atlarsa ekran boş kalmasın).
         *
         * @param tr Türkçe metin; null olabilir
         * @param en İngilizce metin; null olabilir
         * @return İki dili de dolu metin
         */
        public static Text of(String tr, String en) {
            String t = tr == null ? "" : tr.strip();
            String e = en == null ? "" : en.strip();

            return new Text(t.isEmpty() ? e : t, e.isEmpty() ? t : e);
        }
    }

    /**
     * Modelin döndürdüğü JSON; olasılık içermez, yalnızca beklenen değerler ve gerekçeler.
     *
     * @param summary Türkçe özet
     * @param summaryEn İngilizce özet
     * @param homeGoals Ev sahibi gol beklentisi
     * @param awayGoals Deplasman gol beklentisi
     * @param firstHalfGoals İlk yarı toplam gol beklentisi
     * @param corners Toplam korner beklentisi
     * @param yellowCards Toplam sarı kart beklentisi
     * @param redCards Toplam kırmızı kart beklentisi
     * @param penalties Toplam penaltı beklentisi
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record AiStatsResponse(String summary, String summaryEn, AiMetric homeGoals, AiMetric awayGoals, AiMetric firstHalfGoals,
                                  AiMetric corners, AiMetric yellowCards, AiMetric redCards, AiMetric penalties) {
    }

    /**
     * @param expected Beklenen değer (λ)
     * @param reasoning Türkçe gerekçe
     * @param reasoningEn İngilizce gerekçe
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record AiMetric(Double expected, String reasoning, String reasoningEn) {
    }

    /**
     * Yuvarlanmamış 1 / X / 2 olasılıkları (toplam 1).
     *
     * @param home Ev sahibi
     * @param draw Beraberlik
     * @param away Deplasman
     */
    public record ThreeWay(double home, double draw, double away) {
    }

    /**
     * @param home Ev sahibi golü
     * @param away Deplasman golü
     * @param percent Olasılık (%)
     */
    public record ScoreChance(int home, int away, int percent) {
    }

    /**
     * Maç sonucu olasılıkları (%); home + draw + away her zaman 100.
     *
     * @param home Ev sahibi kazanır
     * @param draw Beraberlik
     * @param away Deplasman kazanır
     * @param bttsYes Karşılıklı gol var
     * @param firstHalfHome İlk yarı ev; ilk yarı beklentisi yoksa null
     * @param firstHalfDraw İlk yarı beraberlik
     * @param firstHalfAway İlk yarı deplasman
     * @param penaltyYes En az bir penaltı; penaltı beklentisi yoksa null
     * @param likelyScores En olası 3 skor
     * @param likelyFirstHalfScores En olası 3 ilk yarı skoru; ilk yarı beklentisi yoksa null
     */
    public record OutcomeProbabilities(int home, int draw, int away, int bttsYes, Integer firstHalfHome, Integer firstHalfDraw,
                                       Integer firstHalfAway, Integer penaltyYes, List<ScoreChance> likelyScores,
                                       List<ScoreChance> likelyFirstHalfScores) {

        /**
         * İlk yarı yüzdeleri değiştirilmiş kopya (piyasa harmanı için).
         *
         * @param percents Yeni ilk yarı yüzdeleri
         * @return Kopya
         */
        public OutcomeProbabilities withFirstHalf(int[] percents) {
            return new OutcomeProbabilities(home, draw, away, bttsYes, percents[0], percents[1], percents[2], penaltyYes, likelyScores,
                likelyFirstHalfScores);
        }
    }

    /**
     * Bir Alt / Üst çizgisinin olasılıkları (%); over + under her zaman 100.
     *
     * @param line Çizgi (ör. 2.5)
     * @param over Üst
     * @param under Alt
     */
    public record LineProbability(BigDecimal line, int over, int under) {
    }

    /**
     * Bir maç istatistiğinin tahmini.
     *
     * @param metric İstatistik
     * @param label Ekrandaki adı
     * @param expected Beklenen değer (λ)
     * @param rangeMin Dağılımın 10. yüzdeliği
     * @param rangeMax Dağılımın 90. yüzdeliği
     * @param lines Alt / Üst çizgileri; korner için boş
     * @param reasoning Gerekçe
     */
    public record StatProjection(StatMetric metric, Text label, BigDecimal expected, int rangeMin, int rangeMax,
                                 List<LineProbability> lines, Text reasoning) {
    }

    /**
     * Tahmin listesindeki bir seçenek.
     *
     * @param rank Sıra (1'den başlar)
     * @param label Ekrandaki adı ("MS 1")
     * @param market Pazar adı (sonuçlandırmada kullanılır)
     * @param selection Seçim adı (sonuçlandırmada kullanılır)
     * @param confidence Hesaplanan gerçekleşme olasılığı (%); modelin verdiği bir puan değildir
     * @param reasoning Gerekçe
     * @param rawConfidence Kalibrasyondan önceki olasılık (%); kalibrasyon uygulanmadıysa null
     */
    public record Prediction(int rank, Text label, String market, String selection, int confidence, Text reasoning, Integer rawConfidence) {
    }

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

    /**
     * @param key Satırın anahtarı (MarketLine.key)
     * @param from İlk oran
     * @param to Güncel oran
     * @param fromAt İlk oranın alındığı an
     */
    public record OddsMove(String key, double from, double to, OffsetDateTime fromAt) {
    }

    /**
     * @param key home, draw, away, over25, bttsYes, fhHome, fhDraw, fhAway
     * @param model Modelin olasılığı (%)
     * @param market Piyasa olasılığı (%); marjı çıkarılmış, şirketlerin ortalaması
     * @param blended Ağırlıklı ortalama (%)
     * @param averageOdd Şirketlerin ortalama oranı
     */
    public record MarketLine(String key, int model, int market, int blended, double averageOdd) {
    }
}
package com.matchforecast.backendv2.forecasts.engine;

/**
 * Poisson dağılımının temel hesapları; v1'deki PoissonMath.
 * Tahminde kullanılan dağılımlar CountDistribution ve ScoreMatrix'tedir.
 */
public final class PoissonMath {

    /**
     * Skor tablosunda takım başına üst sınır; takım λ'sı en fazla 5 iken 10'dan fazla gol olasılığı ihmal edilebilir.
     */
    public static final int MAX_GOALS = 10;

    private PoissonMath() {
    }

    /**
     * P(X = k); faktöriyel taşmasın diye çarpımla hesaplanır.
     *
     * @param lambda Ortalama
     * @param k Değer
     * @return Olasılık
     */
    public static double pmf(double lambda, int k) {
        if (k < 0) {
            return 0;
        }

        double p = Math.exp(-lambda);
        for (int i = 1; i <= k; i++) {
            p *= lambda / i;
        }

        return p;
    }

    /**
     * Olasılığı yüzdeye çevirir (en yakın tam sayı, yarım yukarı; 0-100 arası).
     *
     * @param probability Olasılık (0-1)
     * @return Yüzde
     */
    public static int toPercent(double probability) {
        long percent = Math.round(probability * 100);

        return (int) Math.max(0, Math.min(100, percent));
    }

    /**
     * C# Math.Round(değer, basamak) ile aynı sonuç: ölçeklenir, yarım çifte yuvarlanır, geri bölünür.
     *
     * @param value Sayı
     * @param digits Ondalık basamak
     * @return Yuvarlanmış sayı
     */
    public static double round(double value, int digits) {
        double scale = Math.pow(10, digits);

        return Math.rint(value * scale) / scale;
    }

    /**
     * Üç olasılığı toplamı tam 100 olan yüzdelere çevirir; yuvarlama farkı en büyük değere eklenir.
     *
     * @param values Olasılıklar
     * @return Ev, beraberlik, deplasman yüzdeleri
     */
    public static int[] toPercents(ForecastModels.ThreeWay values) {
        int[] result = {toPercent(values.home()), toPercent(values.draw()), toPercent(values.away())};
        int largest = 0;
        for (int i = 1; i < result.length; i++) {
            if (result[i] > result[largest]) {
                largest = i;
            }
        }

        result[largest] += 100 - (result[0] + result[1] + result[2]);

        return result;
    }
}
package com.matchforecast.backendv2.forecasts.engine;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.util.function.IntToDoubleFunction;

/**
 * Sayı (gol, korner, kart) dağılımının tablosu: pmf[k] = P(X = k), toplamı 1'e normalize edilir; v1'deki CountDistribution.
 * Üst / alt ve aralık hesapları dağılımın türünden bağımsız olarak bu tablo üzerinden yapılır.
 */
public final class CountDistribution {

    private final double[] pmf;

    /**
     * @param pmf Olasılık tablosu; toplamı 1 olmak zorunda değildir
     */
    public CountDistribution(double[] pmf) {
        double sum = 0;
        for (double p : pmf) {
            sum += p;
        }

        if (sum > 0) {
            this.pmf = new double[pmf.length];
            for (int i = 0; i < pmf.length; i++) {
                this.pmf[i] = pmf[i] / sum;
            }
        } else {
            this.pmf = new double[] {1.0};
        }
    }

    /**
     * "n.5 Üst" = en az n+1 = P(X > floor(line)).
     *
     * @param line Çizgi
     * @return Olasılık
     */
    public double over(BigDecimal line) {
        int k = line.setScale(0, RoundingMode.FLOOR).intValueExact();
        double sum = 0;
        for (int i = Math.max(0, k + 1); i < pmf.length; i++) {
            sum += pmf[i];
        }

        return Math.max(0, Math.min(1, sum));
    }

    /**
     * P(X ≤ k) ≥ probability olan en küçük k; aralık için 0.10 ve 0.90 kullanılır.
     *
     * @param probability Olasılık
     * @return Değer
     */
    public int quantile(double probability) {
        double sum = 0;
        for (int k = 0; k < pmf.length; k++) {
            sum += pmf[k];
            if (sum >= probability - 1e-12) {
                return k;
            }
        }

        return pmf.length - 1;
    }

    /**
     * Poisson dağılımı.
     *
     * @param lambda Ortalama
     * @return Dağılım
     */
    public static CountDistribution poisson(double lambda) {
        return new CountDistribution(table(lambda, k -> PoissonMath.pmf(lambda, k), Math.sqrt(Math.max(lambda, 0))));
    }

    /**
     * Negatif binom (ortalama λ, dağılım parametresi r): Var = λ + λ²/r; r büyüdükçe Poisson'a yaklaşır.
     * Korner ve kartlar maçtan maça Poisson'un varsaydığından fazla değişir; üst / alt yüzdeleri uçlarda daha temkinli olur.
     * R ≤ 0 veya ortalama ≤ 0 ise Poisson kullanılır.
     *
     * @param mean Ortalama
     * @param r Dağılım parametresi
     * @return Dağılım
     */
    public static CountDistribution negativeBinomial(double mean, double r) {
        if (r <= 0 || mean <= 0) {
            return poisson(mean);
        }

        double q = r / (r + mean);

        return new CountDistribution(table(mean, k -> negativeBinomialPmf(k, r, q), Math.sqrt(mean + mean * mean / r)));
    }

    // P(X = k) = Γ(k + r) / (k! Γ(r)) · q^r · (1 − q)^k; taşmasın diye tekrarlamalı çarpımla.
    private static double negativeBinomialPmf(int k, double r, double q) {
        double p = Math.pow(q, r);
        for (int i = 1; i <= k; i++) {
            p *= (i - 1 + r) / i * (1 - q);
        }

        return p;
    }

    // Tablo, olasılık kütlesinin pratikte tamamını kapsayacak uzunlukta (ortalama + 12 standart sapma + 10).
    private static double[] table(double mean, IntToDoubleFunction pmf, double standardDeviation) {
        int max = (int) Math.ceil(Math.max(mean, 0) + 12 * standardDeviation + 10);
        double[] values = new double[max + 1];
        for (int k = 0; k <= max; k++) {
            values[k] = pmf.applyAsDouble(k);
        }

        return values;
    }
}
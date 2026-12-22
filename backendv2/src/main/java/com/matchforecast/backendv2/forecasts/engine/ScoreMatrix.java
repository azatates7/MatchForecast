package com.matchforecast.backendv2.forecasts.engine;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;

/**
 * Ev ve deplasman gollerinin birlikte dağılımı (skor tablosu, 0-10 gol); v1'deki ScoreMatrix.
 * Dixon-Coles düzeltmesi: rho < 0 iken 0-0 ve 1-1 artar, 1-0 ve 0-1 azalır; bağımsız Poisson'un beraberliği düşük hesaplaması giderilir.
 * Rho = 0 => bağımsız Poisson.
 */
public final class ScoreMatrix {

    private final double[][] p;

    /**
     * Bir skor hücresi.
     *
     * @param home Ev sahibi golü
     * @param away Deplasman golü
     * @param probability Olasılık
     */
    public record Cell(int home, int away, double probability) {
    }

    /**
     * @param homeLambda Ev sahibi gol beklentisi
     * @param awayLambda Deplasman gol beklentisi
     * @param rho Dixon-Coles parametresi
     */
    public ScoreMatrix(double homeLambda, double awayLambda, double rho) {
        int n = PoissonMath.MAX_GOALS;
        p = new double[n + 1][n + 1];
        double total = 0;
        for (int h = 0; h <= n; h++) {
            for (int a = 0; a <= n; a++) {
                double value = PoissonMath.pmf(homeLambda, h) * PoissonMath.pmf(awayLambda, a) * tau(h, a, homeLambda, awayLambda, rho);
                p[h][a] = Math.max(value, 0);
                total += p[h][a];
            }
        }

        for (int h = 0; h <= n; h++) {
            for (int a = 0; a <= n; a++) {
                p[h][a] /= total;
            }
        }
    }

    private static double tau(int h, int a, double l, double m, double rho) {
        if (h == 0 && a == 0) {
            return 1 - l * m * rho;
        } else if (h == 0 && a == 1) {
            return 1 + l * rho;
        } else if (h == 1 && a == 0) {
            return 1 + m * rho;
        } else if (h == 1 && a == 1) {
            return 1 - rho;
        }

        return 1;
    }

    /**
     * Tüm skor hücreleri (satır satır: ev 0-10, her biri için deplasman 0-10).
     *
     * @return Hücreler
     */
    public List<Cell> cells() {
        List<Cell> cells = new ArrayList<>();
        for (int h = 0; h < p.length; h++) {
            for (int a = 0; a < p.length; a++) {
                cells.add(new Cell(h, a, p[h][a]));
            }
        }

        return cells;
    }

    /**
     * En olası skorlar: olasılığa göre azalan, eşitlikte az gollü önce (sıralama kararlıdır).
     *
     * @param count Skor sayısı
     * @return Skorlar
     */
    public List<Cell> likely(int count) {
        return cells().stream()
            .sorted(Comparator.comparingDouble(Cell::probability).reversed().thenComparingInt(c -> c.home() + c.away()))
            .limit(count)
            .toList();
    }

    /**
     * @return 1 / X / 2 olasılıkları
     */
    public ForecastModels.ThreeWay outcome() {
        double home = 0;
        double draw = 0;
        double away = 0;
        for (int h = 0; h < p.length; h++) {
            for (int a = 0; a < p.length; a++) {
                if (h > a) {
                    home += p[h][a];
                } else if (h == a) {
                    draw += p[h][a];
                } else {
                    away += p[h][a];
                }
            }
        }

        return new ForecastModels.ThreeWay(home, draw, away);
    }

    /**
     * @return İki takımın da gol atma olasılığı
     */
    public double bothTeamsScore() {
        double sum = 0;
        for (int h = 1; h < p.length; h++) {
            for (int a = 1; a < p.length; a++) {
                sum += p[h][a];
            }
        }

        return sum;
    }

    /**
     * @return Toplam gol dağılımı (ev + deplasman)
     */
    public CountDistribution total() {
        int n = PoissonMath.MAX_GOALS;
        double[] pmf = new double[2 * n + 1];
        for (int h = 0; h <= n; h++) {
            for (int a = 0; a <= n; a++) {
                pmf[h + a] += p[h][a];
            }
        }

        return new CountDistribution(pmf);
    }
}
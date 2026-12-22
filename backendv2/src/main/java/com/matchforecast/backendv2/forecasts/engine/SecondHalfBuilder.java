package com.matchforecast.backendv2.forecasts.engine;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.OffsetDateTime;
import java.util.Comparator;
import java.util.List;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.ScoreChance;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.Text;
import com.matchforecast.backendv2.matches.MatchDetails.MatchStatistics;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.json.JsonMapper;

/**
 * İkinci yarı analizinin hesabı; v1'deki SecondHalfBuilder. Model ikinci yarının beklenen değerlerini verir (SecondHalfPrompt); burada:
 * - Gol: Dixon-Coles skor tablosu ikinci yarı için kurulur. İkinci yarı gol olasılıkları doğrudan bu tablodan; maç sonu olasılıkları her hücreye ilk yarı skoru eklenerek hesaplanır.
 * - Sonraki gol: ikinci yarıda hiç gol olmaması tablodaki 0-0; gol olursa sahibinin payı λ_ev / (λ_ev + λ_dep).
 * - Korner ve sarı kart: maç öncesi analizdeki gibi negatif binom; çizgi beklentiye en yakın x.5 (ör. 4.6 => 4.5).
 * Değerler makul aralığa sıkıştırılır (model uç değer yazarsa tablo bozulmasın). Yuvarlama v1 ile aynı (yarımda çifte).
 */
public final class SecondHalfBuilder {

    private static final JsonMapper JSON = JsonMapper.builder().build();
    private static final BigDecimal HALF = new BigDecimal("0.5");

    private SecondHalfBuilder() {
    }

    /**
     * Modelin cevabı.
     *
     * @param homeGoals İkinci yarıda ev sahibinin beklenen golü
     * @param awayGoals İkinci yarıda deplasmanın beklenen golü
     * @param corners İkinci yarıdaki toplam korner
     * @param yellowCards İkinci yarıdaki toplam sarı kart
     * @param summary Özet (Türkçe)
     * @param summaryEn Özet (İngilizce)
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record AiResponse(Double homeGoals, Double awayGoals, Double corners, Double yellowCards, String summary, String summaryEn) {
    }

    /**
     * İkinci yarı analizi: devre arasında bir kez üretilir, sonra değiştirilmez (tahmindeki "secondHalf"); v1'deki SecondHalfForecast. Yüzdeler 0-100 tam sayı.
     *
     * @param generatedAt Üretildiği an
     * @param halftimeHome Üretildiği andaki ilk yarı skoru (ev sahibi)
     * @param halftimeAway Üretildiği andaki ilk yarı skoru (deplasman)
     * @param expectedHomeGoals İkinci yarıda ev sahibinin beklenen golü
     * @param expectedAwayGoals İkinci yarıda deplasmanın beklenen golü
     * @param goalYes İkinci yarıda en az bir gol
     * @param over15 İkinci yarıda 2 veya daha fazla gol
     * @param finalHome Maç sonu ev sahibi kazanır
     * @param finalDraw Maç sonu beraberlik
     * @param finalAway Maç sonu deplasman kazanır
     * @param bothTeamsScore Maç sonunda iki takımın da gol atmış olması
     * @param likelyFinalScores En olası 3 maç sonu skoru
     * @param nextGoalHome Sonraki golü ev sahibi atar
     * @param nextGoalAway Sonraki golü deplasman atar
     * @param noMoreGoals Maçta başka gol olmaz
     * @param expectedCorners İkinci yarıda beklenen korner
     * @param cornersLine Korner çizgisi
     * @param cornersOver Korner çizgisinin üstü
     * @param expectedYellowCards İkinci yarıda beklenen sarı kart
     * @param yellowCardsLine Sarı kart çizgisi
     * @param yellowCardsOver Sarı kart çizgisinin üstü
     * @param summary Kısa özet (Türkçe ve İngilizce)
     * @param firstHalf Analizde kullanılan ilk yarı istatistikleri; alınamadıysa null
     */
    public record SecondHalfForecast(OffsetDateTime generatedAt, int halftimeHome, int halftimeAway, double expectedHomeGoals, double expectedAwayGoals,
                                     int goalYes, int over15, int finalHome, int finalDraw, int finalAway, int bothTeamsScore,
                                     List<ScoreChance> likelyFinalScores, int nextGoalHome, int nextGoalAway, int noMoreGoals, double expectedCorners,
                                     BigDecimal cornersLine, int cornersOver, double expectedYellowCards, BigDecimal yellowCardsLine, int yellowCardsOver,
                                     Text summary, MatchStatistics firstHalf) {
    }

    /**
     * Model ```json bloğu ya da ön metin eklerse ilk { ... son } aralığı alınır.
     *
     * @param raw Modelin cevabı
     * @return Cevap
     * @throws IllegalArgumentException JSON yoksa, okunamıyorsa ya da gol beklentisi yoksa
     */
    public static AiResponse parse(String raw) {
        int start = raw == null ? -1 : raw.indexOf('{');
        int end = raw == null ? -1 : raw.lastIndexOf('}');
        if (start < 0 || end <= start) {
            throw new IllegalArgumentException("Second-half response has no JSON object.");
        }

        AiResponse response;
        try {
            response = JSON.readValue(raw.substring(start, end + 1), AiResponse.class);
        } catch (JacksonException ex) {
            throw new IllegalArgumentException("Second-half response could not be read: " + ex.getMessage(), ex);
        }

        if (response == null || response.homeGoals() == null || response.awayGoals() == null) {
            throw new IllegalArgumentException("Second-half response has no goal expectations.");
        }

        return response;
    }

    /**
     * @param ai Modelin cevabı
     * @param htHome İlk yarı skoru (ev sahibi)
     * @param htAway İlk yarı skoru (deplasman)
     * @param firstHalf İlk yarı istatistikleri; yoksa null
     * @param options Tahmin ayarları
     * @param now Şimdi
     * @return İkinci yarı analizi
     */
    public static SecondHalfForecast build(AiResponse ai, int htHome, int htAway, MatchStatistics firstHalf, ForecastProperties options, OffsetDateTime now) {
        double maxGoals = Math.max(0.5, options.maxTeamGoals() / 2);
        double home = clamp(value(ai.homeGoals(), 0), 0.05, maxGoals);
        double away = clamp(value(ai.awayGoals(), 0), 0.05, maxGoals);
        double corners = clamp(value(ai.corners(), 5), 0.5, options.maxCorners() / 2);
        double yellow = clamp(value(ai.yellowCards(), 2.5), 0.2, options.maxYellowCards() / 2);

        ScoreMatrix matrix = new ScoreMatrix(home, away, options.dixonColesRho());
        List<ScoreMatrix.Cell> cells = matrix.cells();
        CountDistribution total = matrix.total();

        double finalHome = 0;
        double finalDraw = 0;
        double finalAway = 0;
        double btts = 0;
        double noGoal = 0;
        for (ScoreMatrix.Cell cell : cells) {
            int fh = htHome + cell.home();
            int fa = htAway + cell.away();
            if (fh > fa) {
                finalHome += cell.probability();
            } else if (fh == fa) {
                finalDraw += cell.probability();
            } else {
                finalAway += cell.probability();
            }

            if (fh > 0 && fa > 0) {
                btts += cell.probability();
            }

            if (cell.home() == 0 && cell.away() == 0) {
                noGoal += cell.probability();
            }
        }

        List<ScoreChance> likely = cells.stream()
            .sorted(Comparator.comparingDouble(ScoreMatrix.Cell::probability).reversed().thenComparingInt(c -> c.home() + c.away()))
            .limit(3)
            .map(c -> new ScoreChance(htHome + c.home(), htAway + c.away(), pct(c.probability())))
            .toList();

        double homeShare = home / (home + away);
        BigDecimal cornersLine = line(corners);
        BigDecimal yellowLine = line(yellow);

        return new SecondHalfForecast(now, htHome, htAway, round(home, 2), round(away, 2),
            pct(total.over(HALF)), pct(total.over(new BigDecimal("1.5"))),
            pct(finalHome), pct(finalDraw), pct(finalAway), pct(btts),
            likely,
            pct((1 - noGoal) * homeShare), pct((1 - noGoal) * (1 - homeShare)), pct(noGoal),
            round(corners, 1), cornersLine, pct(CountDistribution.negativeBinomial(corners, options.cornersDispersion()).over(cornersLine)),
            round(yellow, 1), yellowLine, pct(CountDistribution.negativeBinomial(yellow, options.yellowCardsDispersion()).over(yellowLine)),
            Text.of(ai.summary(), ai.summaryEn()),
            firstHalf);
    }

    /**
     * Beklentinin tam kısmının yarım üstü (en az 0.5): 4.6 => 4.5, 4.1 => 4.5, 0.3 => 0.5. Böylece "üst" olasılığı ~%50 civarı kalır.
     *
     * @param expected Beklenen değer
     * @return Çizgi
     */
    public static BigDecimal line(double expected) {
        return BigDecimal.valueOf(Math.floor(expected)).add(HALF).max(HALF).setScale(1, RoundingMode.UNNECESSARY);
    }

    private static int pct(double p) {
        return (int) Math.rint(clamp(p, 0, 1) * 100);
    }

    private static double round(double value, int scale) {
        return new BigDecimal(value).setScale(scale, RoundingMode.HALF_EVEN).doubleValue();
    }

    private static double value(Double value, double fallback) {
        return value == null ? fallback : value;
    }

    private static double clamp(double value, double min, double max) {
        return Math.max(min, Math.min(max, value));
    }
}
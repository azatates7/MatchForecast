package com.matchforecast.backendv2.forecasts;

import java.math.BigDecimal;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.Comparator;
import java.util.List;
import java.util.Objects;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.matchforecast.backendv2.matches.MatchSummary;

/**
 * Bitmiş maçta kayıtlı tahminin seçenek seçenek sonucu ("Tahmin nasıl sonuçlandı ?"); v1'deki ForecastSettlement + PredictionSettler ile aynı kurallar.
 * Sonuç önce match_results'tan okunur (sarı kart dahil); henüz yoksa ve maç normal sürede bittiyse (FT) maç bilgisindeki skorla değerlendirilir, sarı kart seçenekleri o zamana kadar "bekliyor" (null) kalır.
 * Uzatmaya giden maçta (AET / PEN) maç bilgisindeki skor uzatmayı içerdiği için kayıt beklenir.
 */
public final class ForecastSettlement {

    private ForecastSettlement() {
    }

    /**
     * Kayıtlı tahminin (forecasts.result_json) değerlendirmede kullanılan kısmı.
     *
     * @param match Maç (id, kickoff)
     * @param generatedAt Tahminin üretildiği an (metin; yanıtta v1'deki gibi aynen döner)
     * @param outcomes Sonuç olasılıkları
     * @param stats İstatistik beklentileri
     * @param predictions Seçenekler
     * @param lineups İlk 11'ler (yalnızca sayısı kullanılır)
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record StoredForecast(StoredMatch match, String generatedAt, Outcomes outcomes, List<Stat> stats,
                                 List<Pick> predictions, List<Object> lineups) {
    }

    /**
     * @param id Maç numarası
     * @param kickoff Başlama zamanı
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record StoredMatch(int id, OffsetDateTime kickoff) {
    }

    /**
     * @param home Ev sahibi kazanır (%)
     * @param draw Beraberlik (%)
     * @param away Deplasman kazanır (%)
     * @param firstHalfHome İlk yarı ev (%)
     * @param firstHalfDraw İlk yarı beraberlik (%)
     * @param firstHalfAway İlk yarı deplasman (%)
     * @param likelyScores En olası skorlar
     * @param likelyFirstHalfScores En olası ilk yarı skorları
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Outcomes(int home, int draw, int away, Integer firstHalfHome, Integer firstHalfDraw, Integer firstHalfAway,
                           List<ScoreChance> likelyScores, List<ScoreChance> likelyFirstHalfScores) {
    }

    /**
     * @param home Ev sahibi golü
     * @param away Deplasman golü
     * @param percent Olasılık (%)
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record ScoreChance(int home, int away, int percent) {
    }

    /**
     * @param metric İstatistik adı (HomeGoals, AwayGoals...; v1 enum'u ad olarak yazar)
     * @param expected Beklenen değer
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Stat(String metric, BigDecimal expected) {
    }

    /**
     * @param tr Türkçe
     * @param en İngilizce
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record LocalizedText(String tr, String en) {
    }

    /**
     * @param rank Sıra
     * @param label Etiket
     * @param market Pazar (ör. "Goals Over/Under")
     * @param selection Seçim (ör. "Over 2.5")
     * @param confidence Güven (%)
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Pick(int rank, LocalizedText label, String market, String selection, int confidence) {
    }

    /**
     * Maç sonucu (match_results satırı ya da maç bilgisinden geçici sonuç).
     *
     * @param homeGoals Ev golü
     * @param awayGoals Deplasman golü
     * @param halfTimeHomeGoals İlk yarı ev golü
     * @param halfTimeAwayGoals İlk yarı deplasman golü
     * @param homeYellowCards Ev sarı kart
     * @param awayYellowCards Deplasman sarı kart
     */
    public record Result(Integer homeGoals, Integer awayGoals, Integer halfTimeHomeGoals, Integer halfTimeAwayGoals,
                         Integer homeYellowCards, Integer awayYellowCards) {
    }

    /**
     * Yanıt; v1'deki MatchSettlementResponse ile aynı alanlar.
     *
     * @param fixtureId Maç numarası
     * @param homeGoals Ev golü
     * @param awayGoals Deplasman golü
     * @param halfTimeHomeGoals İlk yarı ev golü
     * @param halfTimeAwayGoals İlk yarı deplasman golü
     * @param generatedAt Tahminin üretildiği an
     * @param beforeKickoff Tahmin maçtan önce mi üretildi (başlamadan en çok 1 saat sonra dahil)
     * @param withLineups Tahmin ilk 11'ler açıklandıktan sonra mı üretildi
     * @param expectedHome Beklenen ev golü
     * @param expectedAway Beklenen deplasman golü
     * @param picks Seçenekler ve sonuçları
     * @param hits Tutan seçenek sayısı
     * @param settled Sonuçlanan seçenek sayısı
     * @param firstHalf İlk yarı 1-X-2 sonucu
     * @param fullTime Maç sonu 1-X-2 sonucu
     */
    public record Response(int fixtureId, int homeGoals, int awayGoals, Integer halfTimeHomeGoals, Integer halfTimeAwayGoals,
                           String generatedAt, boolean beforeKickoff, boolean withLineups, BigDecimal expectedHome, BigDecimal expectedAway,
                           List<SettledPick> picks, int hits, int settled, SettledOutcome firstHalf, SettledOutcome fullTime) {
    }

    /**
     * @param rank Sıra
     * @param label Etiket
     * @param market Pazar
     * @param selection Seçim
     * @param confidence Güven (%)
     * @param hit Tuttu mu; sonuçlanmadıysa null
     */
    public record SettledPick(int rank, LocalizedText label, String market, String selection, int confidence, Boolean hit) {
    }

    /**
     * @param outcome En olası sonuç (home / draw / away)
     * @param probability Olasılığı (%)
     * @param hit Tuttu mu; skor yoksa null
     * @param score Beklenen skor ("2-1")
     */
    public record SettledOutcome(String outcome, int probability, Boolean hit, String score) {
    }

    /**
     * Kayıt yokken maç bilgisinden geçici sonuç: yalnızca normal sürede biten maç; sarı kart bilinmez.
     *
     * @param match Maç
     * @return Sonuç; değerlendirilemiyorsa null
     */
    public static Result fromMatch(MatchSummary match) {
        if (!"FT".equalsIgnoreCase(match.status()) || match.homeGoals() == null || match.awayGoals() == null) {
            return null;
        }

        return new Result(match.homeGoals(), match.awayGoals(), match.halftimeHome(), match.halftimeAway(), null, null);
    }

    /**
     * Değerlendirmeyi oluşturur.
     *
     * @param forecast Kayıtlı tahmin
     * @param result Maç sonucu
     * @return Yanıt; skor yoksa null
     */
    public static Response build(StoredForecast forecast, Result result) {
        if (result.homeGoals() == null || result.awayGoals() == null) {
            return null;
        }

        int home = result.homeGoals();
        int away = result.awayGoals();
        List<SettledPick> picks = forecast.predictions() == null ? List.of() : forecast.predictions().stream()
            .sorted(Comparator.comparingInt(Pick::rank))
            .map(pick -> new SettledPick(pick.rank(), pick.label(), pick.market(), pick.selection(), pick.confidence(),
                settle(pick.market(), pick.selection(), result)))
            .toList();

        OffsetDateTime generatedAt = OffsetDateTime.parse(forecast.generatedAt());
        boolean beforeKickoff = !generatedAt.minus(Duration.ofHours(1)).isAfter(forecast.match().kickoff());
        Outcomes outcomes = forecast.outcomes();

        return new Response(
            forecast.match().id(), home, away, result.halfTimeHomeGoals(), result.halfTimeAwayGoals(),
            forecast.generatedAt(), beforeKickoff, forecast.lineups() != null && forecast.lineups().size() >= 2,
            expected(forecast, "HomeGoals"), expected(forecast, "AwayGoals"),
            picks, (int) picks.stream().filter(pick -> Boolean.TRUE.equals(pick.hit())).count(),
            (int) picks.stream().filter(pick -> pick.hit() != null).count(),
            firstHalfOutcome(outcomes, result),
            outcome(outcomes.home(), outcomes.draw(), outcomes.away(), home, away, outcomes.likelyScores()));
    }

    /**
     * Seçeneğin sonucu; v1'deki PredictionSettler.Settle ile aynı.
     *
     * @param market Pazar
     * @param selection Seçim
     * @param r Maç sonucu
     * @return Tuttuysa true, tutmadıysa false; değerlendirilemiyorsa null
     */
    public static Boolean settle(String market, String selection, Result r) {
        if (r.homeGoals() == null || r.awayGoals() == null || market == null || selection == null) {
            return null;
        }

        int h = r.homeGoals();
        int a = r.awayGoals();
        Integer hh = r.halfTimeHomeGoals();
        Integer ha = r.halfTimeAwayGoals();

        return switch (market) {
            case "Match Winner" -> winner(selection, h, a);
            case "Double Chance" -> switch (selection) {
                case "Home/Draw" -> h >= a;
                case "Home/Away" -> h != a;
                case "Draw/Away" -> h <= a;
                default -> null;
            };
            case "Goals Over/Under" -> overUnder(selection, h + a);
            case "Both Teams Score" -> switch (selection) {
                case "Yes" -> h > 0 && a > 0;
                case "No" -> h == 0 || a == 0;
                default -> null;
            };
            case "First Half Winner" -> hh == null || ha == null ? null : winner(selection, hh, ha);
            case "Goals Over/Under First Half" -> hh == null || ha == null ? null : overUnder(selection, hh + ha);
            case "Goals Over/Under Second Half" -> hh == null || ha == null ? null : overUnder(selection, h + a - hh - ha);
            case "Home Team Goals" -> overUnder(selection, h);
            case "Away Team Goals" -> overUnder(selection, a);
            case "Yellow Cards Over/Under" -> r.homeYellowCards() != null && r.awayYellowCards() != null
                ? overUnder(selection, r.homeYellowCards() + r.awayYellowCards())
                : null;
            default -> null;
        };
    }

    /**
     * @param selection Home / Draw / Away
     * @param home Ev golü
     * @param away Deplasman golü
     * @return Sonuç
     */
    private static Boolean winner(String selection, int home, int away) {
        return switch (selection) {
            case "Home" -> home > away;
            case "Draw" -> home == away;
            case "Away" -> home < away;
            default -> null;
        };
    }

    /**
     * "Over 2.5" / "Under 2.5"; çizgiler hep buçuklu olduğu için eşitlik (iade) durumu yoktur.
     *
     * @param selection Seçim
     * @param value Gerçekleşen değer
     * @return Sonuç
     */
    private static Boolean overUnder(String selection, int value) {
        String[] parts = selection.split(" ", 2);
        if (parts.length != 2) {
            return null;
        }

        BigDecimal line;
        try {
            line = new BigDecimal(parts[1].trim());
        } catch (NumberFormatException ex) {
            return null;
        }

        int compared = BigDecimal.valueOf(value).compareTo(line);

        return switch (parts[0]) {
            case "Over" -> compared > 0;
            case "Under" -> compared < 0;
            default -> null;
        };
    }

    /**
     * @param forecast Tahmin
     * @param metric İstatistik adı
     * @return Beklenen değer; yoksa null
     */
    private static BigDecimal expected(StoredForecast forecast, String metric) {
        return forecast.stats() == null ? null : forecast.stats().stream()
            .filter(stat -> metric.equals(stat.metric()))
            .map(Stat::expected)
            .filter(Objects::nonNull)
            .findFirst()
            .orElse(null);
    }

    /**
     * @param o Olasılıklar
     * @param result Maç sonucu
     * @return İlk yarı sonucu; olasılık yoksa null
     */
    private static SettledOutcome firstHalfOutcome(Outcomes o, Result result) {
        if (o.firstHalfHome() == null || o.firstHalfDraw() == null || o.firstHalfAway() == null) {
            return null;
        }

        return outcome(o.firstHalfHome(), o.firstHalfDraw(), o.firstHalfAway(), result.halfTimeHomeGoals(), result.halfTimeAwayGoals(),
            o.likelyFirstHalfScores());
    }

    /**
     * 1-X-2'nin en olası sonucu ve tutup tutmadığı; eşitlikte ev sahibi, sonra deplasman önce (ekrandaki öne çıkan tahminle aynı kural).
     * Beklenen skor: en olası skorlardan sonuçla uyumlu ilki, yoksa en olası skor.
     *
     * @param home Ev (%)
     * @param draw Beraberlik (%)
     * @param away Deplasman (%)
     * @param homeGoals Ev golü
     * @param awayGoals Deplasman golü
     * @param scores En olası skorlar
     * @return Sonuç
     */
    private static SettledOutcome outcome(int home, int draw, int away, Integer homeGoals, Integer awayGoals, List<ScoreChance> scores) {
        String outcome;
        int probability;
        if (home >= draw && home >= away) {
            outcome = "home";
            probability = home;
        } else if (away > draw) {
            outcome = "away";
            probability = away;
        } else {
            outcome = "draw";
            probability = draw;
        }

        ScoreChance score = null;
        if (scores != null && !scores.isEmpty()) {
            score = scores.stream().filter(s -> result(s.home(), s.away()).equals(outcome)).findFirst().orElse(scores.get(0));
        }

        String scoreText = score == null ? null : score.home() + "-" + score.away();
        if (homeGoals == null || awayGoals == null) {
            return new SettledOutcome(outcome, probability, null, scoreText);
        }

        return new SettledOutcome(outcome, probability, outcome.equals(result(homeGoals, awayGoals)), scoreText);
    }

    /**
     * @param home Ev golü
     * @param away Deplasman golü
     * @return home / draw / away
     */
    private static String result(int home, int away) {
        return home > away ? "home" : home < away ? "away" : "draw";
    }
}
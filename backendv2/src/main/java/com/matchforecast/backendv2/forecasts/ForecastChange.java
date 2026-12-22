package com.matchforecast.backendv2.forecasts;

import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Objects;

import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.push.PushSender.PushMessage;

/**
 * Maç öncesi yenilemede (resmi 11'le) tahmin değişti mi; v1'deki ForecastChange ile aynı kural ve metinler.
 * Maç sonu favorisi (1 / X / 2) ya da onunla uyumlu en olası skor değiştiyse "değişti" sayılır. Skor seçimi ekrandakiyle aynıdır.
 * Tahmin JSON'u (Map) üzerinde çalışır: "outcomes" ve "previous.outcomes" (home, draw, away, likelyScores).
 */
public final class ForecastChange {

    private ForecastChange() {
    }

    private record Pick(String side, Integer home, Integer away) {
    }

    /**
     * @param forecast Yenilenmiş tahmin
     * @return Önceki tahmin varsa ve değiştiyse true
     */
    public static boolean changed(Map<String, Object> forecast) {
        Map<?, ?> previous = previousOutcomes(forecast);

        return previous != null && forecast.get("outcomes") instanceof Map<?, ?> current && !fullTime(previous).equals(fullTime(current));
    }

    /**
     * Bildirim: "Galatasaray – Fenerbahçe: resmi 11'lerle tahmin değişti. Galatasaray kazanır 2-1 => Beraberlik 1-1."
     *
     * @param match Maç
     * @param forecast Yenilenmiş tahmin (changed true dönmüş)
     * @param language Kullanıcının dili
     * @return Bildirim
     */
    public static PushMessage message(MatchSummary match, Map<String, Object> forecast, String language) {
        boolean english = language != null && language.toLowerCase(Locale.ROOT).startsWith("en");
        String teams = match.homeTeam() + " – " + match.awayTeam();
        String change = text(match, fullTime(Objects.requireNonNull(previousOutcomes(forecast))), english) + " => "
            + text(match, fullTime((Map<?, ?>) forecast.get("outcomes")), english);
        String url = "/#match/" + match.id();
        String tag = "match-" + match.id() + "-forecast";

        return english
            ? new PushMessage("Forecast updated", teams + ": forecast changed with the starting XIs. " + change + ".", url, tag)
            : new PushMessage("Tahmin güncellendi", teams + ": resmi 11'lerle tahmin değişti. " + change + ".", url, tag);
    }

    private static Map<?, ?> previousOutcomes(Map<String, Object> forecast) {
        return forecast.get("previous") instanceof Map<?, ?> previous && previous.get("outcomes") instanceof Map<?, ?> outcomes ? outcomes : null;
    }

    private static Pick fullTime(Map<?, ?> outcomes) {
        double home = number(outcomes.get("home"));
        double draw = number(outcomes.get("draw"));
        double away = number(outcomes.get("away"));
        String side = home >= draw && home >= away ? "home" : away > draw ? "away" : "draw";

        List<?> scores = outcomes.get("likelyScores") instanceof List<?> list ? list : List.of();
        Map<?, ?> chosen = null;
        for (Object item : scores) {
            if (item instanceof Map<?, ?> score) {
                double difference = number(score.get("home")) - number(score.get("away"));
                boolean fits = "home".equals(side) ? difference > 0 : "away".equals(side) ? difference < 0 : difference == 0;
                if (fits) {
                    chosen = score;
                    break;
                }
            }
        }

        if (chosen == null && !scores.isEmpty() && scores.get(0) instanceof Map<?, ?> first) {
            chosen = first;
        }

        return chosen == null ? new Pick(side, null, null) : new Pick(side, (int) number(chosen.get("home")), (int) number(chosen.get("away")));
    }

    private static double number(Object value) {
        return value instanceof Number number ? number.doubleValue() : 0;
    }

    private static String text(MatchSummary match, Pick pick, boolean english) {
        String side = switch (pick.side()) {
            case "home" -> match.homeTeam() + (english ? " win" : " kazanır");
            case "away" -> match.awayTeam() + (english ? " win" : " kazanır");
            default -> english ? "Draw" : "Beraberlik";
        };

        return pick.home() == null ? side : side + " " + pick.home() + "-" + pick.away();
    }
}

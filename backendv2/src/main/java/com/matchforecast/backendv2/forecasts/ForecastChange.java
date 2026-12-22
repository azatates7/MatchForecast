package com.matchforecast.backendv2.forecasts;

import java.util.List;
import java.util.Locale;
import java.util.Objects;

import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import com.matchforecast.backendv2.models.common.forecast.OutcomeProbabilities;
import com.matchforecast.backendv2.models.common.forecast.ScoreChance;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.push.PushSender.PushMessage;

/**
 * Maç öncesi yenilemede (resmi 11'le) tahmin değişti mi; v1'deki ForecastChange ile aynı kural ve metinler.
 * Maç sonu favorisi (1 / X / 2) ya da onunla uyumlu en olası skor değiştiyse "değişti" sayılır. Skor seçimi ekrandakiyle aynıdır.
 * Tahminin outcomes ve previous.outcomes alanlarına bakar.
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
    public static boolean changed(ForecastResult forecast) {
        OutcomeProbabilities previous = previousOutcomes(forecast);

        return previous != null && forecast.outcomes() != null && !fullTime(previous).equals(fullTime(forecast.outcomes()));
    }

    /**
     * Bildirim: "Galatasaray – Fenerbahçe: resmi 11'lerle tahmin değişti. Galatasaray kazanır 2-1 => Beraberlik 1-1."
     *
     * @param match Maç
     * @param forecast Yenilenmiş tahmin (changed true dönmüş)
     * @param language Kullanıcının dili
     * @return Bildirim
     */
    public static PushMessage message(MatchSummary match, ForecastResult forecast, String language) {
        boolean english = language != null && language.toLowerCase(Locale.ROOT).startsWith("en");
        String teams = match.homeTeam() + " – " + match.awayTeam();
        String change = text(match, fullTime(Objects.requireNonNull(previousOutcomes(forecast))), english) + " => "
            + text(match, fullTime(forecast.outcomes()), english);
        String url = "/#match/" + match.id();
        String tag = "match-" + match.id() + "-forecast";

        return english
            ? new PushMessage("Forecast updated", teams + ": forecast changed with the starting XIs. " + change + ".", url, tag)
            : new PushMessage("Tahmin güncellendi", teams + ": resmi 11'lerle tahmin değişti. " + change + ".", url, tag);
    }

    private static OutcomeProbabilities previousOutcomes(ForecastResult forecast) {
        return forecast.previous() == null ? null : forecast.previous().outcomes();
    }

    private static Pick fullTime(OutcomeProbabilities outcomes) {
        String side = outcomes.home() >= outcomes.draw() && outcomes.home() >= outcomes.away() ? "home"
            : outcomes.away() > outcomes.draw() ? "away" : "draw";
        List<ScoreChance> scores = outcomes.likelyScores() == null ? List.of() : outcomes.likelyScores();
        ScoreChance chosen = scores.stream()
            .filter(score -> side.equals(score.home() > score.away() ? "home" : score.home() < score.away() ? "away" : "draw"))
            .findFirst()
            .orElse(scores.isEmpty() ? null : scores.get(0));

        return chosen == null ? new Pick(side, null, null) : new Pick(side, chosen.home(), chosen.away());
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

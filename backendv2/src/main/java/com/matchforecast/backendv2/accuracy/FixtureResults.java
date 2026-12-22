package com.matchforecast.backendv2.accuracy;

import java.util.ArrayList;
import java.util.List;

import com.matchforecast.backendv2.matches.ApiFootballModels.ApiFootballResponse;
import tools.jackson.databind.JsonNode;

/**
 * API-Football fixtures?ids= cevabından maç sonuçları; v1'deki ApiFootballResultProvider ile aynı kurallar.
 * - Skor score.fulltime / score.halftime'dan: uzatmalı ve penaltılı maçta da 90 dakikanın skoru ("goals" uzatma gollerini de içerir).
 * - Sarı kart maç istatistiğinden, yalnızca normal sürede biten maçta (istatistik uzatmayı 90 dakikadan ayırmaz).
 */
public final class FixtureResults {

    private FixtureResults() {
    }

    /**
     * @param errors Hata alanı
     * @param response Maçlar
     */
    public record Response(Object errors, JsonNode response) implements ApiFootballResponse {
    }

    /**
     * @param fixtureId Maç numarası
     * @param status Durum kodu
     * @param homeGoals Ev sahibinin 90 dakika golü; oynanmadıysa null
     * @param awayGoals Deplasmanın 90 dakika golü; oynanmadıysa null
     * @param halfTimeHomeGoals Ev sahibinin ilk yarı golü; yoksa null
     * @param halfTimeAwayGoals Deplasmanın ilk yarı golü; yoksa null
     * @param homeYellowCards Ev sahibinin sarı kartı; bilinmiyorsa null
     * @param awayYellowCards Deplasmanın sarı kartı; bilinmiyorsa null
     */
    public record FixtureResult(int fixtureId, String status, Integer homeGoals, Integer awayGoals, Integer halfTimeHomeGoals,
                                Integer halfTimeAwayGoals, Integer homeYellowCards, Integer awayYellowCards) {
    }

    /**
     * @param response API-Football cevabı
     * @return Sonuçlar; numarası olmayan kayıt atlanır
     */
    public static List<FixtureResult> parse(Response response) {
        List<FixtureResult> results = new ArrayList<>();
        if (response == null || response.response() == null || !response.response().isArray()) {
            return results;
        }

        for (JsonNode item : response.response()) {
            Integer id = number(item.path("fixture").path("id"));
            if (id == null) {
                continue;
            }

            String status = item.path("fixture").path("status").path("short").asString("");
            JsonNode score = item.path("score");
            boolean regularTime = "FT".equals(status);
            results.add(new FixtureResult(id, status,
                number(score.path("fulltime").path("home")), number(score.path("fulltime").path("away")),
                number(score.path("halftime").path("home")), number(score.path("halftime").path("away")),
                regularTime ? yellowCards(item, "home") : null, regularTime ? yellowCards(item, "away") : null));
        }

        return results;
    }

    // Kart görmeyen takımda değer null gelir => 0; istatistik ya da satır hiç yoksa null.
    private static Integer yellowCards(JsonNode item, String side) {
        Integer teamId = number(item.path("teams").path(side).path("id"));
        if (teamId == null) {
            return null;
        }

        for (JsonNode team : item.path("statistics")) {
            if (!teamId.equals(number(team.path("team").path("id")))) {
                continue;
            }

            for (JsonNode statistic : team.path("statistics")) {
                if ("Yellow Cards".equals(statistic.path("type").asString(""))) {
                    return cards(statistic.path("value"));
                }
            }

            return null;
        }

        return null;
    }

    private static Integer cards(JsonNode value) {
        if (value.isNull()) {
            return 0;
        } else if (value.isString() && value.stringValue().trim().matches("\\d{1,3}")) {
            return Integer.valueOf(value.stringValue().trim());
        }

        return number(value);
    }

    private static Integer number(JsonNode value) {
        return value.isNumber() ? value.intValue() : null;
    }
}

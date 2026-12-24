package com.matchforecast.backendv2.accuracy;

import java.util.ArrayList;
import java.util.List;

import com.matchforecast.backendv2.matches.ApiFootballModels.ApiFootballResponse;
import tools.jackson.databind.JsonNode;

/**
 * API-Football fixtures?ids= cevabından maç sonuçları; v1'deki ApiFootballResultProvider ile aynı kurallar.
 * - Skor score.fulltime / score.halftime'dan: uzatmalı ve penaltılı maçta da 90 dakikanın skoru ("goals" uzatma gollerini de içerir).
 * - Sarı kart maç istatistiğinden; istatistik yoksa ya da maç uzatmaya gittiyse (istatistik uzatmayı 90 dakikadan ayırmaz) olaylardan, 90. dakikaya kadar.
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
            Cards cards = cards(item, status);
            results.add(new FixtureResult(id, status,
                number(score.path("fulltime").path("home")), number(score.path("fulltime").path("away")),
                number(score.path("halftime").path("home")), number(score.path("halftime").path("away")),
                cards.home(), cards.away()));
        }

        return results;
    }

    /**
     * @param home Ev sahibinin sarı kartı; bilinmiyorsa null
     * @param away Deplasmanın sarı kartı; bilinmiyorsa null
     */
    private record Cards(Integer home, Integer away) {
    }

    private static Cards cards(JsonNode item, String status) {
        if ("FT".equals(status)) {
            Cards statistics = new Cards(yellowCards(item, "home"), yellowCards(item, "away"));
            if (statistics.home() != null && statistics.away() != null) {
                return statistics;
            }
        }

        return "FT".equals(status) || "AET".equals(status) || "PEN".equals(status) ? eventCards(item) : new Cards(null, null);
    }

    // Olaylardaki sarı kartlar (90. dakikaya kadar). Hiç kart olayı yoksa kart verisi gelmemiş olabilir => null.
    private static Cards eventCards(JsonNode item) {
        Integer homeId = number(item.path("teams").path("home").path("id"));
        Integer awayId = number(item.path("teams").path("away").path("id"));
        int home = 0;
        int away = 0;
        boolean any = false;
        for (JsonNode event : item.path("events")) {
            Integer minute = number(event.path("time").path("elapsed"));
            if (!"Card".equals(event.path("type").asString("")) || minute == null || minute > 90) {
                continue;
            }

            any = true;
            Integer team = number(event.path("team").path("id"));
            if (!"Yellow Card".equals(event.path("detail").asString("")) || team == null) {
                continue;
            }

            if (team.equals(homeId)) {
                home++;
            } else if (team.equals(awayId)) {
                away++;
            }
        }

        return any ? new Cards(home, away) : new Cards(null, null);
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

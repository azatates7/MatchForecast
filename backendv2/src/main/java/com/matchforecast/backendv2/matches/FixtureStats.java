package com.matchforecast.backendv2.matches;

import java.util.ArrayList;
import java.util.List;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.matchforecast.backendv2.matches.MatchDetails.StatisticsItem;
import com.matchforecast.backendv2.matches.MatchDetails.TeamMatchStats;

/**
 * Bitmiş lig maçının takım istatistikleri (fixtures?ids=): sezon ortalamaları (SeasonRatings) için; v1'deki FixtureStats.
 *
 * @param fixtureId Maç numarası
 * @param homeXg Ev sahibinin xG'si; sağlayıcı vermediyse null
 * @param awayXg Deplasman takımının xG'si; sağlayıcı vermediyse null
 * @param corners İki takımın toplam korneri; istatistik yoksa null
 * @param yellowCards İki takımın toplam sarı kartı; istatistik yoksa null
 */
public record FixtureStats(int fixtureId, Double homeXg, Double awayXg, Integer corners, Integer yellowCards) {

    /**
     * @param errors Hata alanı
     * @param response Maçlar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Response(Object errors, List<Item> response) implements ApiFootballModels.ApiFootballResponse {
    }

    /**
     * @param fixture Maç
     * @param statistics İki takımın istatistikleri
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Item(ApiFootballModels.Fixture fixture, List<StatisticsItem> statistics) {
    }

    /**
     * @param response Cevap
     * @return İki takımının da istatistiği olan maçlar
     */
    static List<FixtureStats> parse(Response response) {
        List<FixtureStats> result = new ArrayList<>();
        if (response == null || response.response() == null) {
            return result;
        }

        for (Item item : response.response()) {
            if (item == null || item.fixture() == null || item.statistics() == null || item.statistics().size() < 2) {
                continue;
            }

            TeamMatchStats home = MatchDetails.teamStats(item.statistics().get(0));
            TeamMatchStats away = MatchDetails.teamStats(item.statistics().get(1));
            // Kart görülmeyen takımda API 0 yerine null verir; korner varsa istatistik gelmiş demektir.
            boolean hasStats = home.corners() != null || away.corners() != null;
            result.add(new FixtureStats(item.fixture().id(), home.expectedGoals(), away.expectedGoals(),
                hasStats ? Integer.valueOf(number(home.corners()) + number(away.corners())) : null,
                hasStats ? Integer.valueOf(number(home.yellowCards()) + number(away.yellowCards())) : null));
        }

        return result;
    }

    private static int number(Integer value) {
        return value == null ? 0 : value;
    }
}

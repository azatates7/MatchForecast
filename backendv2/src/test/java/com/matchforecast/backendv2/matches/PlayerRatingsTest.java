package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchEvent;
import com.matchforecast.backendv2.models.common.match.MatchPlayerRatings;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.PlayerRating;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Oyuncu puanları: v1'deki sıralama (resmi 11 sırası, sonra en çok oynayan yedek), oynamayanın atlanması ve olay işaretleri.
 */
class PlayerRatingsTest {

    private final JsonMapper json = JsonMapper.builder().build();

    private static final MatchSummary MATCH = new MatchSummary(9, OffsetDateTime.parse("2026-12-21T19:00:00+03:00"), "Süper Lig", "Turkey",
        "Galatasaray", "Fenerbahçe", "FT", 90, null, null, 1, 0, 645, 611, null, null, null, null, null, 203, 2026, null);

    @Test
    void playersAreOrderedByLineupThenMinutes() {
        String body = """
            {"errors":[],"response":[
              {"team":{"id":611},"players":[{"player":{"id":20,"name":"Away GK"},"statistics":[{"games":{"minutes":90,"position":"G","rating":"6.8","substitute":false},"goals":{"total":0,"assists":0}}]}]},
              {"team":{"id":645},"players":[
                {"player":{"id":2,"name":"Striker"},"statistics":[{"games":{"minutes":70,"position":"F","rating":"7.85","captain":true,"substitute":false},"goals":{"total":1,"assists":null}}]},
                {"player":{"id":1,"name":"Keeper"},"statistics":[{"games":{"minutes":90,"position":"G","rating":"7.1","substitute":false},"goals":{"total":null}}]},
                {"player":{"id":3,"name":"Late Sub"},"statistics":[{"games":{"minutes":5,"position":"M","rating":null,"substitute":false},"goals":{}}]},
                {"player":{"id":4,"name":"Early Sub"},"statistics":[{"games":{"minutes":20,"position":"D","rating":"6.5","substitute":true},"goals":{}}]},
                {"player":{"id":5,"name":"Unused"},"statistics":[{"games":{"minutes":null,"position":"D","rating":null,"substitute":true},"goals":{}}]}
              ]}
            ]}
            """;
        List<TeamLineup> lineups = List.of(new TeamLineup("Galatasaray", "4-3-3",
            List.of(new LineupPlayer("Keeper", 1, "Goalkeeper", 1, null), new LineupPlayer("Striker", 9, "Attacker", 2, null)), TeamLineup.OFFICIAL, null));

        MatchPlayerRatings ratings = PlayerRatings.parse(json.readValue(body, PlayerRatings.PlayersResponse.class), MATCH, lineups);

        assertThat(ratings.home()).extracting(PlayerRating::name).containsExactly("Keeper", "Striker", "Early Sub", "Late Sub");
        assertThat(ratings.home().get(1).rating()).isEqualTo(7.8);
        assertThat(ratings.home().get(1).captain()).isTrue();
        assertThat(ratings.home().get(3).substitute()).isTrue();
        assertThat(ratings.home().get(3).rating()).isNull();
        assertThat(ratings.homeFormation()).isEqualTo("4-3-3");
        assertThat(ratings.awayFormation()).isNull();
        assertThat(ratings.away()).extracting(PlayerRating::position).containsExactly("Goalkeeper");

        MatchPlayerRatings marked = PlayerRatings.applyEvents(ratings, List.of(
            new MatchEvent(70, null, "home", "Substitution", "Early Sub", 4, "Striker", 2, null, null),
            new MatchEvent(80, null, "away", "RedCard", "Away GK", 20, null, null, null, null)));
        assertThat(marked.home().get(1).subbedOff()).isEqualTo(70);
        assertThat(marked.home().get(2).subbedOn()).isEqualTo(70);
        assertThat(marked.away().get(0).sentOff()).isTrue();
    }

    @Test
    void abbreviatedNamesAreExpandedWithTheFirstName() {
        assertThat(PlayerRatings.fullName("O. Buruk", "Okan")).isEqualTo("Okan Buruk");
        assertThat(PlayerRatings.fullName("J. Mourinho", "José Mário")).isEqualTo("José Mourinho");
        assertThat(PlayerRatings.fullName("Pep Guardiola", "Josep")).isEqualTo("Pep Guardiola");
        assertThat(PlayerRatings.fullName("A. Smith", "Bob")).isEqualTo("A. Smith");
        assertThat(PlayerRatings.fullName(" ", "Bob")).isNull();
    }
}
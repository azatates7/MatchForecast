package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Instant;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;

import com.matchforecast.backendv2.jobs.PreMatchRefreshTask;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchOverrideStore;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.referees.RefereePhotos;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Tahmine okunurken eklenen güncel bilgiler (v1'deki WithLiveDetailsAsync).
 */
class ForecastLiveDetailsTest {

    private final JsonMapper json = JsonMapper.builder().build();
    private final MatchProvider matches = mock(MatchProvider.class);
    private final MatchDataProvider data = mock(MatchDataProvider.class);
    private final MatchOverrideStore overrides = mock(MatchOverrideStore.class);
    private final RefereePhotos photos = mock(RefereePhotos.class);
    private final PreMatchRefreshTask preMatch = mock(PreMatchRefreshTask.class);

    private ForecastLiveDetails details(String now) {
        return new ForecastLiveDetails(matches, data, mock(SquadValues.class), overrides, photos, preMatch, json,
            Clock.fixed(Instant.parse(now), ZoneOffset.UTC), 45);
    }

    private static MatchSummary match(String status) {
        return new MatchSummary(7, OffsetDateTime.parse("2026-12-22T20:00:00+03:00"), "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", status, null, null, null, null, null, 1, 2, null, null, null, null, null, 203, 2026, null);
    }

    private static TeamLineup official(String team) {
        return new TeamLineup(team, "4-4-2", List.of(new LineupPlayer("Mauro Icardi", 9, "Attacker", 50, null)), TeamLineup.OFFICIAL, null,
            List.of(new LineupPlayer("Yedek", 20, "Defender", 60, null)));
    }

    @SuppressWarnings("unchecked")
    private Map<String, Object> forecast(List<TeamLineup> lineups) {
        Map<String, Object> absences = new HashMap<>(Map.of("state", "Ready", "sources", List.of(), "broadcast", "bein sports 1",
            "players", new ArrayList<>(List.of(Map.of("team", "Galatasaray", "player", "Mauro Icardi", "status", "Doubtful", "playerId", 50),
                Map.of("team", "Galatasaray", "player", "Okan Kaya", "status", "Doubtful", "playerId", 51))),
            "form", new ArrayList<>(List.of(Map.of("team", "Galatasaray", "last5", "LLLLL", "xgFor", 1.7, "xgAgainst", 0.9, "xgMatches", 5, "points", 30))),
            "referee", new HashMap<>(Map.of("name", "Halil Umut Meler"))));
        Map<String, Object> forecast = new HashMap<>();
        forecast.put("match", json.convertValue(match("NS"), Map.class));
        forecast.put("generatedAt", "2026-12-22T09:00:00+03:00");
        forecast.put("lineups", lineups == null ? null : json.convertValue(lineups, List.class));
        forecast.put("lineupsAfterForecast", false);
        forecast.put("absences", absences);

        return forecast;
    }

    @Test
    void beforeTheLineupWindowOnlyTheRefreshTimeAndFormAreAdded() {
        when(preMatch.enabled()).thenReturn(true);
        when(data.recentMatches(1)).thenReturn(List.of(new TeamRecentMatch(OffsetDateTime.parse("2026-12-18T20:00:00+03:00"), "Süper Lig", "W", 3, "Rize",
            true, 2, 0, null, null)));
        Map<String, Object> forecast = forecast(null);

        details("2026-12-22T12:00:00Z").apply(forecast);

        assertThat(forecast.get("preMatchRefreshAt")).isEqualTo("2026-12-22T19:15+03:00");
        assertThat(forecast.get("lineups")).isNull();
        verify(data, never()).lineups(7);
        verify(matches, never()).getMatch(7);
        Map<?, ?> absences = (Map<?, ?>) forecast.get("absences");
        assertThat(absences.get("broadcast")).isEqualTo("beIN SPORTS 1");
        Map<?, ?> form = (Map<?, ?>) ((List<?>) absences.get("form")).get(0);
        assertThat(form.get("last5")).isEqualTo("W");
        // Yeniden hesaplanamayan alanlar kayıttan korunur.
        assertThat(form.get("xgFor")).isEqualTo(1.7);
        assertThat(form.get("points")).isEqualTo(30);
    }

    @Test
    void lineupsAnnouncedLaterAreAddedAndAbsencesReconciled() {
        when(data.lineups(7)).thenReturn(List.of(official("Galatasaray")));
        when(overrides.broadcasts()).thenReturn(Map.of(7, "trt spor"));
        when(photos.find("Halil Umut Meler")).thenReturn(new RefereePhotos.Photo("p.jpg", "page"));
        Map<String, Object> forecast = forecast(null);

        details("2026-12-22T16:30:00Z").apply(forecast);

        assertThat((List<?>) forecast.get("lineups")).hasSize(1);
        assertThat(forecast.get("lineupsAfterForecast")).isEqualTo(true);
        assertThat(forecast.get("preMatchRefreshAt")).isNull();
        Map<?, ?> absences = (Map<?, ?>) forecast.get("absences");
        // Resmi kadrodaki oyuncu eksik değildir; kadroda olmayan şüpheli "kadroda yok" olur.
        assertThat((List<?>) absences.get("players")).singleElement().satisfies(player -> {
            assertThat(((Map<?, ?>) player).get("player")).isEqualTo("Okan Kaya");
            assertThat(((Map<?, ?>) player).get("status")).isEqualTo("NotInSquad");
        });
        assertThat(absences.get("broadcast")).isEqualTo("TRT Spor");
        assertThat(((Map<?, ?>) absences.get("referee")).get("photo")).isEqualTo("p.jpg");
    }

    @Test
    void startedMatchGetsTheCurrentStatusAndMissingBench() {
        when(matches.getMatch(7)).thenReturn(Optional.of(match("FT")));
        when(data.finishedLineups(7)).thenReturn(List.of(official("Galatasaray")));
        TeamLineup withoutBench = new TeamLineup("Galatasaray", "4-4-2", official("Galatasaray").players(), TeamLineup.OFFICIAL, null);
        Map<String, Object> forecast = forecast(List.of(withoutBench));

        details("2026-12-23T09:00:00Z").apply(forecast);

        assertThat(((Map<?, ?>) forecast.get("match")).get("status")).isEqualTo("FT");
        assertThat(((Map<?, ?>) ((List<?>) forecast.get("lineups")).get(0)).get("substitutes")).isNotNull();
        // Tahmin resmi 11 ile üretilmişti; yalnızca yedekler tamamlandı.
        assertThat(forecast.get("lineupsAfterForecast")).isEqualTo(false);
    }

    @Test
    void failuresKeepTheStoredForecast() {
        when(matches.getMatch(any(Integer.class))).thenThrow(new IllegalStateException("x"));
        when(data.lineups(7)).thenThrow(new IllegalStateException("x"));
        when(data.recentMatches(1)).thenThrow(new IllegalStateException("x"));
        Map<String, Object> forecast = forecast(null);

        details("2026-12-22T17:30:00Z").apply(forecast);

        assertThat(((Map<?, ?>) forecast.get("match")).get("status")).isEqualTo("NS");
        Map<?, ?> form = (Map<?, ?>) ((List<?>) ((Map<?, ?>) forecast.get("absences")).get("form")).get(0);
        assertThat(form.get("last5")).isEqualTo("LLLLL");
        assertThat(form.get("points")).isEqualTo(30);
    }
}

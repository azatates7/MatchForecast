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
import java.util.List;
import java.util.Map;
import java.util.Optional;

import com.matchforecast.backendv2.forecasts.absences.ScoreNews;
import com.matchforecast.backendv2.jobs.PreMatchRefreshTask;
import com.matchforecast.backendv2.matches.BroadcastPages;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchOverrideStore;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.AiScore;
import com.matchforecast.backendv2.models.common.forecast.RefereeInfo;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.referees.LineupPages;
import com.matchforecast.backendv2.referees.RefereePages;
import com.matchforecast.backendv2.referees.RefereePhotos;
import org.junit.jupiter.api.Test;

/**
 * Tahmine okunurken eklenen güncel bilgiler (v1'deki WithLiveDetailsAsync).
 */
class ForecastLiveDetailsTest {

    private final MatchProvider matches = mock(MatchProvider.class);
    private final MatchDataProvider data = mock(MatchDataProvider.class);
    private final MatchOverrideStore overrides = mock(MatchOverrideStore.class);
    private final BroadcastPages broadcastPages = mock(BroadcastPages.class);
    private final RefereePages refereePages = mock(RefereePages.class);
    private final RefereePhotos photos = mock(RefereePhotos.class);
    private final ScoreNews scoreNews = mock(ScoreNews.class);
    private final PreMatchRefreshTask preMatch = mock(PreMatchRefreshTask.class);

    private ForecastLiveDetails details(String now) {
        return new ForecastLiveDetails(matches, data, mock(SquadValues.class), overrides, broadcastPages, refereePages,
            new LineupPages(refereePages, data, "https://example.test/"), photos, scoreNews, preMatch,
            Clock.fixed(Instant.parse(now), ZoneOffset.UTC), 45);
    }

    private static MatchSummary match(String status) {
        return new MatchSummary(7, OffsetDateTime.parse("2026-12-22T20:00:00+03:00"), "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", status, null, null, null, null, null, 1, 2, null, null, null, null, null, 203, 2026, null);
    }

    private static TeamLineup official(String team) {
        return new TeamLineup(team, "4-4-2", List.of(new LineupPlayer("Mauro Icardi", 9, "Attacker", 50, null)), TeamLineup.OFFICIAL, null,
            List.of(new LineupPlayer("Yedek", 20, "Defender", 60, null)));
    }

    private static ForecastResult forecast(List<TeamLineup> lineups) {
        return ForecastSamples.read("""
            {"generatedAt":"2026-12-22T09:00:00+03:00","absences":{"state":"Ready","sources":[],"broadcast":"bein sports 1",
             "players":[{"team":"Galatasaray","player":"Mauro Icardi","status":"Doubtful","playerId":50},
                        {"team":"Galatasaray","player":"Okan Kaya","status":"Doubtful","playerId":51}],
             "form":[{"team":"Galatasaray","last5":"LLLLL","xgFor":1.7,"xgAgainst":0.9,"xgMatches":5,"points":30}],
             "referee":{"name":"Halil Umut Meler"}}}
            """).withMatch(match("NS")).withLineups(lineups, false);
    }

    @Test
    void beforeTheLineupWindowOnlyTheRefreshTimeAndFormAreAdded() {
        when(preMatch.enabled()).thenReturn(true);
        when(data.recentMatches(1)).thenReturn(List.of(new TeamRecentMatch(OffsetDateTime.parse("2026-12-18T20:00:00+03:00"), "Süper Lig", "W", 3, "Rize",
            true, 2, 0, null, null)));

        ForecastResult forecast = details("2026-12-22T12:00:00Z").apply(forecast(null));

        assertThat(forecast.preMatchRefreshAt()).isEqualTo("2026-12-22T19:15+03:00");
        assertThat(forecast.lineups()).isNull();
        verify(data, never()).lineups(7);
        verify(matches, never()).getMatch(7);
        AbsenceReport absences = forecast.absences();
        assertThat(absences.broadcast()).isEqualTo("beIN SPORTS 1");
        TeamForm form = absences.form().get(0);
        assertThat(form.last5()).isEqualTo("W");
        // Yeniden hesaplanamayan alanlar kayıttan korunur.
        assertThat(form.xgFor()).isEqualTo(1.7);
        assertThat(form.points()).isEqualTo(30);
    }

    /** Tahminden sonra yayımlanan haberin skoru okunurken eklenir; tahminin kendi skoru değişmez. */
    @Test
    void aiScoresPublishedLaterAreAdded() {
        AiScore own = new AiScore("Gemini", 2, 1);
        AiScore kumru = new AiScore("Kumru", 3, 1, "Haber", "https://haber.example/1");
        when(scoreNews.find(any())).thenReturn(List.of(new AiScore("Gemini", 0, 0, "Haber", "https://haber.example/1"), kumru));

        ForecastResult forecast = details("2026-12-22T12:00:00Z")
            .apply(forecast(null).withInsights(new MatchInsights(List.of(), List.of(), List.of(own), List.of(), List.of(), List.of(), null)));

        assertThat(forecast.insights().aiScores()).containsExactly(own, kumru);
    }

    @Test
    void lineupsAnnouncedLaterAreAddedAndAbsencesReconciled() {
        when(data.lineups(7)).thenReturn(List.of(official("Galatasaray")));
        when(overrides.broadcasts()).thenReturn(Map.of(7, "trt spor"));
        when(photos.find("Halil Umut Meler")).thenReturn(new RefereePhotos.Photo("p.jpg", "page"));

        ForecastResult forecast = details("2026-12-22T16:30:00Z").apply(forecast(null));

        assertThat(forecast.lineups()).hasSize(1);
        assertThat(forecast.lineupsAfterForecast()).isTrue();
        assertThat(forecast.preMatchRefreshAt()).isNull();
        AbsenceReport absences = forecast.absences();
        // Resmi kadrodaki oyuncu eksik değildir; kadroda olmayan şüpheli "kadroda yok" olur.
        assertThat(absences.players()).singleElement().satisfies(player -> {
            assertThat(player.player()).isEqualTo("Okan Kaya");
            assertThat(player.status()).isEqualTo("NotInSquad");
        });
        assertThat(absences.broadcast()).isEqualTo("TRT Spor");
        assertThat(absences.referee().photo()).isEqualTo("p.jpg");
    }

    // Resmi ve muhtemel kadroya sezon ortalaması okunurken yazılır: önce numarayla, numarasız oyuncu tam adıyla; puanı olmayan değişmez.
    @Test
    void seasonRatingsAreAddedToTheLineups() {
        when(data.playerSeasonStats(1, 2026)).thenReturn(List.of(stats(50, "M. Icardi", 7.42), stats(60, "Yedek", null)));
        when(data.playerSeasonStats(2, 2026)).thenReturn(List.of(stats(70, "Fred", 7.1)));
        TeamLineup probable = new TeamLineup("Fenerbahçe", "4-4-2", List.of(new LineupPlayer("Fred", null, null, null, null)), TeamLineup.PROBABLE, null);
        ForecastResult stored = forecast(List.of(official("Galatasaray")));

        ForecastResult forecast = details("2026-12-22T12:00:00Z").apply(stored.withAbsences(stored.absences().withLineups(List.of(probable))));

        TeamLineup home = forecast.lineups().get(0);
        assertThat(home.players().get(0).rating()).isEqualTo(7.42);
        assertThat(home.substitutes().get(0).rating()).isNull();
        assertThat(forecast.absences().lineups().get(0).players().get(0).rating()).isEqualTo(7.1);
        assertThat(forecast.lineupsAfterForecast()).isFalse();
    }

    private static PlayerSeasonStats stats(int id, String name, Double rating) {
        return new PlayerSeasonStats(id, name, 10, 10, 900, 1, 1, rating, 0, 0, 0, 0, 0);
    }

    // Tahminden sonra değişen hakem: TFF'nin ataması gösterilir, fotoğraf da onundur.
    @Test
    void refereeComesFromTheFederationPage() {
        when(refereePages.find(any())).thenReturn(new RefereePages.Officials("Yasin Kol", "Sarper Barış Saka", null));
        when(photos.find("Yasin Kol")).thenReturn(new RefereePhotos.Photo("k.jpg", "page"));

        RefereeInfo referee = details("2026-12-22T12:00:00Z").apply(forecast(null)).absences().referee();

        assertThat(List.of(referee.name(), referee.var(), referee.photo(), referee.country())).containsExactly("Yasin Kol", "Sarper Barış Saka", "k.jpg", "tr");
    }

    @Test
    void startedMatchGetsTheCurrentStatusAndMissingBench() {
        when(matches.getMatch(7)).thenReturn(Optional.of(match("FT")));
        when(data.finishedLineups(7)).thenReturn(List.of(official("Galatasaray")));
        TeamLineup withoutBench = new TeamLineup("Galatasaray", "4-4-2", official("Galatasaray").players(), TeamLineup.OFFICIAL, null);

        ForecastResult forecast = details("2026-12-23T09:00:00Z").apply(forecast(List.of(withoutBench)));

        assertThat(forecast.match().status()).isEqualTo("FT");
        assertThat(forecast.lineups().get(0).substitutes()).isNotNull();
        // Tahmin resmi 11 ile üretilmişti; yalnızca yedekler tamamlandı.
        assertThat(forecast.lineupsAfterForecast()).isFalse();
    }

    @Test
    void failuresKeepTheStoredForecast() {
        when(matches.getMatch(any(Integer.class))).thenThrow(new IllegalStateException("x"));
        when(data.lineups(7)).thenThrow(new IllegalStateException("x"));
        when(data.recentMatches(1)).thenThrow(new IllegalStateException("x"));

        ForecastResult forecast = details("2026-12-22T17:30:00Z").apply(forecast(null));

        assertThat(forecast.match().status()).isEqualTo("NS");
        TeamForm form = forecast.absences().form().get(0);
        assertThat(form.last5()).isEqualTo("LLLLL");
        assertThat(form.points()).isEqualTo(30);
    }
}

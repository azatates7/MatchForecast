package com.matchforecast.backendv2.fixtures;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.Mockito.doThrow;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.times;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.time.Clock;
import java.time.Duration;
import java.time.Instant;
import java.time.LocalDate;
import java.time.LocalTime;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.Set;

import com.matchforecast.backendv2.config.ApiFootballProperties;
import com.matchforecast.backendv2.config.FixtureCalendarProperties;
import com.matchforecast.backendv2.config.JobsProperties;
import com.matchforecast.backendv2.jobs.JobRunStore;
import com.matchforecast.backendv2.matches.ApiFootballClient;
import com.matchforecast.backendv2.matches.ApiFootballException;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.match.FixtureCalendar;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import org.springframework.http.HttpStatus;
import tools.jackson.databind.json.JsonMapper;

/**
 * Haftalık fikstür dosyası: hangi maçlar saklanır, alınamayan gün, kota sınırı ve yenileme zamanı (v1'deki FixtureCalendarTests).
 */
class FixtureCalendarTest {

    private static final int DAYS_AHEAD = 5;
    private static final LocalDate TODAY = LocalDate.of(2026, 12, 22);

    @TempDir
    private Path folder;

    private final MatchProvider matches = mock(MatchProvider.class);
    private final ApiFootballClient client = mock(ApiFootballClient.class);
    private final JobRunStore runs = mock(JobRunStore.class);
    private final Clock clock = Clock.fixed(Instant.parse("2026-12-22T09:00:00Z"), MatchProvider.ISTANBUL);
    private final List<Duration> pauses = new ArrayList<>();
    private Path file;
    private FixtureCalendarStore store;
    private FixtureCalendarUpdater updater;

    @BeforeEach
    void setUp() {
        file = folder.resolve("storage").resolve("fixtures.json");
        FixtureCalendarProperties properties = properties(true);
        store = new FixtureCalendarStore(properties, JsonMapper.builder().build());
        updater = new FixtureCalendarUpdater(matches, client, store, runs, properties, clock) {
            @Override
            void pause(Duration duration) {
                pauses.add(duration);
            }
        };
        when(runs.popularTeams()).thenReturn(Set.of());
        when(client.remainingQuota(any())).thenReturn(null);
        when(matches.dayFixtures(any())).thenAnswer(call -> {
            LocalDate day = call.getArgument(0);

            return List.of(match((int) day.toEpochDay(), day));
        });
    }

    private FixtureCalendarProperties properties(boolean enabled) {
        return new FixtureCalendarProperties(enabled, file.toString(), DAYS_AHEAD, 7, 10, 0);
    }

    private static LocalDate day(int offset) {
        return TODAY.plusDays(offset);
    }

    private static MatchSummary match(int id, LocalDate day) {
        return match(id, day, "Süper Lig", "Turkey", "NS", 1);
    }

    private static MatchSummary match(int id, LocalDate day, String league, String country, String status, int homeId) {
        return new MatchSummary(id, day.atTime(LocalTime.of(20, 0)).atZone(MatchProvider.ISTANBUL).toOffsetDateTime(), league, country, "Göztepe", "Rizespor",
            status, null, null, null, null, null, homeId, 2, null, null, null, null, null, null, null, null);
    }

    private static FixtureCalendar calendar(OffsetDateTime updatedAt, List<LocalDate> missing, MatchSummary... matches) {
        return new FixtureCalendar(updatedAt, day(-5), day(4), missing, List.of(matches));
    }

    @Test
    void keepsPopularLeaguesAndTeamsFromTheDayAfterTomorrow() throws IOException {
        when(runs.popularTeams()).thenReturn(Set.of(77));
        when(matches.dayFixtures(day(3))).thenReturn(List.of(match(1, day(3)), match(2, day(3), "Premier League", "Ethiopia", "NS", 1),
            match(3, day(3), "Pro League", "Saudi-Arabia", "NS", 77), match(4, day(3), "Süper Lig", "Turkey", "FT", 1)));

        FixtureCalendar calendar = updater.update().orElseThrow();

        assertThat(calendar.from()).isEqualTo(day(2));
        assertThat(calendar.to()).isEqualTo(day(DAYS_AHEAD));
        assertThat(calendar.matches()).filteredOn(match -> match.kickoff().toLocalDate().equals(day(3))).extracting(MatchSummary::id).containsExactly(1, 3);
        assertThat(calendar.missingDays()).isEmpty();
        verify(matches, times(DAYS_AHEAD - 1)).dayFixtures(any());
        // Dosyadan okunan, yazılanla aynıdır; boş alanlar yazılmaz.
        assertThat(store.read().orElseThrow().matches()).isEqualTo(calendar.matches());
        assertThat(Files.readString(file)).contains("\"updatedAt\":\"2026-12-22T09:00:00Z\"", "\"from\":\"2026-12-24\"").doesNotContain("null");
    }

    @Test
    void readsTheFileWrittenByV1() throws IOException {
        Files.createDirectories(file.getParent());
        Files.writeString(file, """
            {"updatedAt":"2026-12-22T01:00:00.1234567+00:00","from":"2026-12-24","to":"2027-01-28","missingDays":["2026-12-30"],
             "matches":[{"id":9,"kickoff":"2026-12-24T20:00:00+03:00","league":"S\\u00FCper Lig","country":"Turkey","homeTeam":"Rizespor","awayTeam":"G\\u00F6ztepe","status":"TBD"}]}
            """);

        FixtureCalendar calendar = store.read().orElseThrow();

        assertThat(calendar.missingDays()).containsExactly(LocalDate.of(2026, 12, 30));
        assertThat(calendar.matches()).singleElement().satisfies(match -> {
            assertThat(match.awayTeam()).isEqualTo("Göztepe");
            assertThat(match.kickoff()).isEqualTo(OffsetDateTime.parse("2026-12-24T20:00:00+03:00"));
        });
    }

    @Test
    void keepsOldMatchesOfAFailedDayButNotMovedOnes() {
        store.write(calendar(OffsetDateTime.parse("2026-12-15T04:00:00Z"), List.of(), match(10, day(3)), match(11, day(3)), match(12, day(4))));
        when(matches.dayFixtures(day(3))).thenThrow(new ApiFootballException(HttpStatus.BAD_GATEWAY, "HTTP 500"));
        when(matches.dayFixtures(day(4))).thenReturn(List.of(match(11, day(4))));

        FixtureCalendar calendar = updater.update().orElseThrow();

        assertThat(calendar.missingDays()).containsExactly(day(3));
        assertThat(calendar.matches()).extracting(MatchSummary::id).contains(10).doesNotContain(12);
        assertThat(calendar.matches()).filteredOn(match -> match.id() == 11).singleElement()
            .satisfies(match -> assertThat(match.kickoff().toLocalDate()).isEqualTo(day(4)));
    }

    @Test
    void stopsAfterTwoFailuresInARowAndLeavesTheFileUntouched() {
        doThrow(new ApiFootballException(HttpStatus.BAD_REQUEST, "plan")).when(matches).dayFixtures(any());

        assertThat(updater.update()).isEmpty();
        assertThat(file).doesNotExist();
        verify(matches, times(2)).dayFixtures(any());
    }

    @Test
    void waitsAMinuteAndRetriesOnceWhenRateLimited() {
        when(matches.dayFixtures(day(2))).thenThrow(new ApiFootballException(HttpStatus.TOO_MANY_REQUESTS, "rate")).thenReturn(List.of(match(5, day(2))));

        assertThat(updater.update().orElseThrow().missingDays()).isEmpty();
        assertThat(pauses).contains(Duration.ofSeconds(61));
        verify(matches, times(2)).dayFixtures(day(2));
    }

    @Test
    void leavesQuotaForLiveMatches() {
        when(client.remainingQuota(TODAY)).thenReturn(10);

        assertThat(updater.update()).isEmpty();
        verify(matches, never()).dayFixtures(any());
    }

    @Test
    void brokenFileIsTreatedAsMissing() throws IOException {
        Files.createDirectories(file.getParent());
        Files.writeString(file, "{");

        assertThat(store.read()).isEmpty();
    }

    @Test
    void taskNeedsItsOwnSwitchTheFeatureAndTheApiKey() {
        assertThat(task(true, true, "key").enabled()).isTrue();
        assertThat(task(false, true, "key").enabled()).isFalse();
        assertThat(task(true, false, "key").enabled()).isFalse();
        assertThat(task(true, true, "").enabled()).isFalse();
    }

    @Test
    void failedUpdateIsNotRepeatedEveryHour() {
        doThrow(new ApiFootballException(HttpStatus.BAD_REQUEST, "plan")).when(matches).dayFixtures(any());
        FixtureCalendarTask task = task(true, true, "key");

        task.runOnce();
        task.runOnce();

        verify(matches, times(2)).dayFixtures(any());
    }

    private FixtureCalendarTask task(boolean job, boolean feature, String apiKey) {
        return new FixtureCalendarTask(store, updater, properties(feature), new JobsProperties(false, false, false, false, false, false, false, false, job),
            new ApiFootballProperties("https://example.test", apiKey, "Europe/Istanbul", "", 30), clock);
    }

    @ParameterizedTest
    @CsvSource({
        ", false, 15, , true",      // Dosya yok: hemen
        ", false, 15, 5, false",    // Az önce denendi
        "144, false, 4, , false",
        "168, false, 4, , true",
        "168, false, 15, , false",  // Gündüz beklenir
        "192, false, 15, , true",   // Gece kaçtı
        "24, true, 4, , true",      // Eksik gün ertesi gece tamamlanır
        "10, true, 4, , false"
    })
    void isDueWeeklyAtNight(Integer ageHours, boolean missingDay, int hour, Integer lastAttemptHours, boolean expected) {
        OffsetDateTime now = OffsetDateTime.parse("2026-12-22T00:00:00+03:00").withHour(hour);
        FixtureCalendar calendar = ageHours == null ? null : calendar(now.minusHours(ageHours), missingDay ? List.of(day(3)) : List.of());

        assertThat(FixtureCalendarTask.isDue(calendar, now, 7, lastAttemptHours == null ? null : now.minusHours(lastAttemptHours))).isEqualTo(expected);
    }

    @ParameterizedTest
    @CsvSource({"' ', 37, 1000", "storage/fixtures.json, 1, 1000", "storage/fixtures.json, 121, 1000", "storage/fixtures.json, 37, -1"})
    void invalidSettingsStopTheStart(String path, int daysAhead, int delayMs) {
        assertThatThrownBy(() -> new FixtureCalendarProperties(true, path, daysAhead, 7, 100, delayMs)).isInstanceOf(IllegalArgumentException.class);
    }
}

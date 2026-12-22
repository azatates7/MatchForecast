package com.matchforecast.backendv2.jobs;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyBoolean;
import static org.mockito.Mockito.doThrow;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.verifyNoMoreInteractions;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Duration;
import java.time.LocalTime;
import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;
import org.quartz.JobDataMap;
import org.quartz.JobDetail;
import org.quartz.JobExecutionContext;
import org.quartz.Scheduler;

/**
 * Arka plan işlerinin çizelgesi, maç öncesi yenileme penceresi ve kaçan gece işinin bulunması.
 */
class BackgroundTasksTest {

    private static final OffsetDateTime NOW = OffsetDateTime.parse("2026-12-22T19:00:00+03:00");

    private static BackgroundTask task(String name, boolean enabled) {
        BackgroundTask task = mock(BackgroundTask.class);
        when(task.name()).thenReturn(name);
        when(task.enabled()).thenReturn(enabled);
        when(task.startDelay()).thenReturn(Duration.ofMinutes(1));
        when(task.interval()).thenReturn(Duration.ofMinutes(5));

        return task;
    }

    private static MatchSummary match(String kickoff, String status) {
        return new MatchSummary(7, OffsetDateTime.parse(kickoff), "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", status, null, null, null, null, null, null, null, null, null, null, null, null, 203, 2026, null);
    }

    @Test
    void schedulesOnlyEnabledTasks() throws Exception {
        Scheduler scheduler = mock(Scheduler.class);

        new BackgroundTaskSchedules(scheduler, List.of(task("on", true), task("off", false)), Clock.systemUTC()).run(null);

        verify(scheduler).scheduleJob(any(JobDetail.class), any(), anyBoolean());
        verifyNoMoreInteractions(scheduler);
    }

    @Test
    void runsTheNamedTaskAndSurvivesItsFailure() {
        BackgroundTask wanted = task("wanted", true);
        BackgroundTask other = task("other", true);
        doThrow(new IllegalStateException("x")).when(wanted).runOnce();
        JobExecutionContext context = mock(JobExecutionContext.class);
        JobDataMap data = new JobDataMap();
        data.put(BackgroundTaskJob.TASK, "wanted");
        when(context.getMergedJobDataMap()).thenReturn(data);

        new BackgroundTaskJob(List.of(other, wanted)).execute(context);

        verify(wanted).runOnce();
        verify(other, never()).runOnce();
    }

    @Test
    void preMatchRefreshIsDueBetweenFiveMinutesAndTheConfiguredLead() {
        assertThat(PreMatchRefreshTask.isDue(match("2026-12-22T19:45:00+03:00", "NS"), NOW, 45)).isTrue();
        assertThat(PreMatchRefreshTask.isDue(match("2026-12-22T19:05:00+03:00", "NS"), NOW, 45)).isTrue();
        assertThat(PreMatchRefreshTask.isDue(match("2026-12-22T19:46:00+03:00", "NS"), NOW, 45)).isFalse();
        assertThat(PreMatchRefreshTask.isDue(match("2026-12-22T19:04:00+03:00", "NS"), NOW, 45)).isFalse();
        assertThat(PreMatchRefreshTask.isDue(match("2026-12-22T19:30:00+03:00", "1H"), NOW, 45)).isFalse();
    }

    @Test
    void findsTheMissedNightlyRunOfToday() {
        List<LocalTime> times = List.of(LocalTime.of(9, 0), LocalTime.of(18, 0), LocalTime.of(23, 45));
        OffsetDateTime planned = OffsetDateTime.parse("2026-12-22T18:00:00+03:00");

        assertThat(DailyForecastCatchUp.missedRun(times, NOW, null)).isEqualTo(planned);
        assertThat(DailyForecastCatchUp.missedRun(times, NOW, planned.minusHours(9))).isEqualTo(planned);
        assertThat(DailyForecastCatchUp.missedRun(times, NOW, planned.plusSeconds(1))).isNull();
        assertThat(DailyForecastCatchUp.missedRun(List.of(), NOW, null)).isNull();
    }

    // 23:45'teki çalışma ertesi günün maçlarını hazırlar: gece yarısından sonra açılan uygulama da onu tamamlar.
    @Test
    void findsTheMissedRunOfLastNight() {
        List<LocalTime> times = List.of(LocalTime.of(23, 45));
        OffsetDateTime afterMidnight = OffsetDateTime.parse("2026-12-23T00:05:00+03:00");
        OffsetDateTime planned = OffsetDateTime.parse("2026-12-22T23:45:00+03:00");

        assertThat(DailyForecastCatchUp.missedRun(times, afterMidnight, planned.minusDays(1))).isEqualTo(planned);
        assertThat(DailyForecastCatchUp.missedRun(times, afterMidnight, null)).isEqualTo(planned);
        assertThat(DailyForecastCatchUp.missedRun(times, afterMidnight, planned.plusSeconds(2))).isNull();
        // Akşam 18:00 çalışması dünün maçları içindi.
        assertThat(DailyForecastCatchUp.missedRun(List.of(LocalTime.of(18, 0)), afterMidnight, null)).isNull();
    }
}

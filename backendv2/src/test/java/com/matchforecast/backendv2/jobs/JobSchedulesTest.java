package com.matchforecast.backendv2.jobs;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.LocalTime;

import org.junit.jupiter.api.Test;

/**
 * Çalışma saatlerinin okunması; v1'deki DailyForecastSchedule.Resolve kuralları.
 */
class JobSchedulesTest {

    @Test
    void timesWinOverCronAndAreSortedDistinct() {
        assertThat(JobSchedules.resolve("12:15, 0:15,12:15, xx", "45 23 * * *")).containsExactly(LocalTime.of(0, 15), LocalTime.of(12, 15));
    }

    @Test
    void dailyCronIsUsedWhenTimesEmpty() {
        assertThat(JobSchedules.resolve("", "30 1 * * *")).containsExactly(LocalTime.of(1, 30));
        assertThat(JobSchedules.resolve(null, "0 */6 * * *")).containsExactly(JobSchedules.DEFAULT_TIME);
    }
}
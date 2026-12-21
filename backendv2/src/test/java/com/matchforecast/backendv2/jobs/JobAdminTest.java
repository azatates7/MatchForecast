package com.matchforecast.backendv2.jobs;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.LocalTime;
import java.util.List;

import org.junit.jupiter.api.Test;

/**
 * Saat değişikliği isteğinin doğrulanması: v1'deki kural (1-6 saat, SS:dd ya da S:dd, sıralı ve tekrarsız).
 */
class JobAdminTest {

    @Test
    void validTimesAreSortedAndDistinct() {
        assertThat(JobAdmin.parseTimes(List.of("12:15", "0:15", " 00:15 "))).containsExactly(LocalTime.of(0, 15), LocalTime.of(12, 15));
        assertThat(JobAdmin.format(List.of(LocalTime.of(12, 15), LocalTime.of(0, 15)))).isEqualTo("00:15,12:15");
    }

    @Test
    void invalidRequestsAreRejected() {
        assertThat(JobAdmin.parseTimes(List.of())).isNull();
        assertThat(JobAdmin.parseTimes(null)).isNull();
        assertThat(JobAdmin.parseTimes(List.of("01:00", "02:00", "03:00", "04:00", "05:00", "06:00", "07:00"))).isNull();
        assertThat(JobAdmin.parseTimes(List.of("24:00"))).isNull();
        assertThat(JobAdmin.parseTimes(List.of("12:5"))).isNull();
        assertThat(JobAdmin.parseTimes(List.of("12:15", "abc"))).isNull();
    }
}
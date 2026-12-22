package com.matchforecast.backendv2.forecasts.absences;

import static org.assertj.core.api.Assertions.assertThat;

import java.net.InetAddress;
import java.net.UnknownHostException;
import java.util.List;

import com.matchforecast.backendv2.forecasts.engine.AbsenceReport.AbsenceSource;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;

/**
 * Kaynak adresi denetimi: yerel / özel adreslere bağlanılmaz (SSRF). IP yazımları DNS'e gitmez.
 */
class SourceLinkCheckerTest {

    @ParameterizedTest
    @ValueSource(strings = {"0.0.0.0", "10.1.2.3", "127.0.0.1", "100.64.0.1", "169.254.169.254", "172.16.0.1", "172.31.255.255", "192.168.1.1", "192.0.0.1",
        "198.18.0.1", "224.0.0.1", "255.255.255.255", "::1", "::", "fe80::1", "fec0::1", "ff02::1", "fc00::1", "fd12::1", "::ffff:127.0.0.1"})
    void localAndReservedAddressesAreNotPublic(String ip) throws UnknownHostException {
        assertThat(SourceLinkChecker.isPublic(InetAddress.getByName(ip))).isFalse();
    }

    @ParameterizedTest
    @ValueSource(strings = {"8.8.8.8", "172.32.0.1", "100.128.0.1", "2606:4700::1111"})
    void internetAddressesArePublic(String ip) throws UnknownHostException {
        assertThat(SourceLinkChecker.isPublic(InetAddress.getByName(ip))).isTrue();
    }

    @Test
    void onlyPlainWebAddressesAreChecked() {
        assertThat(SourceLinkChecker.checkable("https://www.tff.org/haber?id=1")).isNotNull();
        assertThat(SourceLinkChecker.checkable("http://club.example:80/")).isNotNull();
        for (String url : List.of("https://club.example:8443/", "ftp://club.example/", "https://user:x@club.example/", "file:///etc/passwd", "not a url", "/path")) {
            assertThat(SourceLinkChecker.checkable(url)).as(url).isNull();
        }
    }

    @Test
    void missingPagesAreDroppedAndBlockedOnesKept() {
        assertThat(SourceLinkChecker.isFound("HTTP/1.1 200 OK")).isTrue();
        assertThat(SourceLinkChecker.isFound("HTTP/1.1 403 Forbidden\r")).isTrue();
        assertThat(SourceLinkChecker.isFound("HTTP/1.1 404 Not Found")).isFalse();
        assertThat(SourceLinkChecker.isFound("HTTP/1.1 410 Gone")).isFalse();
        assertThat(SourceLinkChecker.isFound("")).isFalse();
    }

    @Test
    void localSourcesAreNeverOpened() {
        assertThat(new SourceLinkChecker().reachable(List.of(new AbsenceSource("Yerel", "http://127.0.0.1/"),
            new AbsenceSource("Metadata", "http://169.254.169.254/latest")))).isEmpty();
    }
}

package com.matchforecast.backendv2.web;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.OffsetDateTime;

import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;

/**
 * Paylaşım önizlemesi (v1'deki ShareControllerTests).
 */
class ShareControllerTest {

    private static final OffsetDateTime NOW = OffsetDateTime.parse("2026-12-21T10:00:00+03:00");

    private static MatchSummary match(String home, String away, String kickoff) {
        return new MatchSummary(1001, OffsetDateTime.parse(kickoff), "Süper Lig", "Turkey", home, away, "NS", null, null, null, null, null, 645, 611,
            null, null, null, null, null, null, null, null);
    }

    @Test
    void htmlWritesMatchTitleDayAndTimeAndRedirectsToTheMatch() {
        String html = ShareController.html(match("Galatasaray", "Fenerbahçe", "2026-12-21T17:00:00Z"), 1001, "https://matchforecast.online", NOW, true);

        assertThat(html)
            .contains("<meta property=\"og:title\" content=\"Galatasaray – Fenerbahçe\">")
            .contains("<meta property=\"og:description\" content=\"Süper Lig · Bugün 20:00 · Yapay zeka destekli maç analizi\">")
            .contains("<meta property=\"og:image\" content=\"https://matchforecast.online/og-image.png\">")
            .contains("<meta http-equiv=\"refresh\" content=\"0;url=/match/1001\">")
            .contains("<meta property=\"og:url\" content=\"https://matchforecast.online/match/1001\">");
    }

    @Test
    void previewBotsAreNotRedirected() {
        assertThat(ShareController.html(null, 5, "https://x.test", NOW, false)).doesNotContain("http-equiv").contains("<a href=\"/match/5\">");
    }

    @Test
    void htmlEscapesNamesAndFallsBackWhenMatchIsUnknown() {
        assertThat(ShareController.html(match("A&B <FC>", "\"C\"", "2026-12-21T17:00:00Z"), 5, "https://x.test", NOW, true))
            .contains("content=\"A&amp;B &lt;FC&gt; – &quot;C&quot;\"");
        assertThat(ShareController.html(null, 5, "https://x.test", NOW, true)).contains("<meta property=\"og:title\" content=\"Maç Analiz\">");
    }

    @Test
    void dayIsWrittenRelativeToTodayInIstanbul() {
        assertThat(ShareController.when(OffsetDateTime.parse("2026-12-21T21:30:00Z"), NOW)).isEqualTo("Yarın 00:30");
        assertThat(ShareController.when(OffsetDateTime.parse("2026-12-26T17:00:00Z"), NOW)).isEqualTo("Cumartesi 20:00");
        assertThat(ShareController.when(OffsetDateTime.parse("2026-12-30T17:00:00Z"), NOW)).isEqualTo("30 Aralık 20:00");
    }
}
package com.matchforecast.backendv2.referees;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyInt;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.io.IOException;
import java.net.InetSocketAddress;
import java.nio.charset.Charset;
import java.time.OffsetDateTime;
import java.util.List;
import java.util.stream.Collectors;
import java.util.stream.IntStream;

import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.sun.net.httpserver.HttpServer;
import org.junit.jupiter.api.Test;

/**
 * API-Football iki takımın resmi 11'ini vermediyse TFF'nin maç sayfasından okunur (v1'deki LineupPagesTests).
 */
class LineupPagesTest {

    private static final MatchSummary CUP = new MatchSummary(1, OffsetDateTime.parse("2026-12-24T13:00:00+03:00"), "Türkiye Kupası", "Turkey",
        "Gaziantep FK", "Balıkesirspor", "1H", null, null, null, null, null, 3573, 3568, null, null, null, null, null, 206, 2026, null);

    private static final List<LineupPlayer> SQUAD = List.of(new LineupPlayer("J. Bacuna", 7, "Midfielder", 10, "bacuna.png"),
        new LineupPlayer("C. Aslan", 81, "Goalkeeper", 11, null), new LineupPlayer("H. Dervişoğlu", 9, "Attacker", 12, null),
        new LineupPlayer("M. Kızıldağ", 3, "Defender", 13, null));

    private static final String PAGE = team(1, List.of("81|CEMİLHAN ASLAN", "7|JUNINHO GRACIELO BACUNA", "28|HALİL İBRAHİM DERVİŞOĞLU", "4|ARDA KIZILDAĞ"))
        + team(2, List.of());

    private final RefereePages refereePages = mock(RefereePages.class);
    private final MatchDataProvider data = mock(MatchDataProvider.class);

    private static String player(int team, String list, int row, String number, String name) {
        String id = "x_grdTakim%d_rpt%s_ctl%02d_".formatted(team, list, row);

        return "<span id=\"" + id + "formaNo\">" + number + ".</span><a id=\"" + id + "lnkOyuncu\" href=\"#\">" + name + "</a>";
    }

    private static String team(int team, List<String> first) {
        return IntStream.range(0, 11).mapToObj(i -> i < first.size() ? first.get(i) : (40 + i) + "|OYUNCU " + (char) ('A' + i) + "DI")
            .map(text -> text.split("\\|")).map(p -> player(team, "Kadrolar", Integer.parseInt(p[0]), p[0], p[1])).collect(Collectors.joining())
            + player(team, "Yedekler", 1, "19", "SERDAR DURSUN")
            + "<a id=\"x_grdTakim" + team + "_rptTeknikKadro_ctl01_lnkTeknikSorumlu\" href=\"#\">VOLKAN  DEM&#304;REL</a>";
    }

    @Test
    void readsElevenBenchAndCoachAndRejectsAnIncompleteEleven() {
        LineupPages.Sheet sheet = LineupPages.parse(PAGE, 1);

        assertThat(sheet.players()).hasSize(11).startsWith(new LineupPages.Listed(81, "CEMİLHAN ASLAN"));
        assertThat(sheet.substitutes()).containsExactly(new LineupPages.Listed(19, "SERDAR DURSUN"));
        assertThat(sheet.coach()).isEqualTo("Volkan Demirel");
        assertThat(LineupPages.parse(player(1, "Kadrolar", 1, "81", "CEMİLHAN ASLAN"), 1)).isNull();
        assertThat(LineupPages.parse("<html>bakım</html>", 1)).isNull();
    }

    // Soyadıyla birlikte numara ya da baş harf tutmalı: "ARDA KIZILDAĞ" kadrodaki "M. Kızıldağ" değildir.
    @Test
    void matchesTheSquadAndKeepsUnknownPlayersByName() {
        TeamLineup lineup = LineupPages.toLineup("Gaziantep FK", LineupPages.parse(PAGE, 1), SQUAD);

        assertThat(lineup.kind()).isEqualTo(TeamLineup.OFFICIAL);
        assertThat(lineup.formation()).isNull();
        assertThat(lineup.players()).startsWith(new LineupPlayer("C. Aslan", 81, "Goalkeeper", 11, null),
            new LineupPlayer("J. Bacuna", 7, "Midfielder", 10, "bacuna.png"), new LineupPlayer("H. Dervişoğlu", 28, "Attacker", 12, null));
        assertThat(lineup.players()).contains(new LineupPlayer("A. Kızıldağ", 4, null, null, null));
    }

    @Test
    void fillsTheMissingTeamAndSharesItThroughTheLineupCache() throws IOException {
        HttpServer server = HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0);
        server.createContext("/", exchange -> {
            byte[] body = PAGE.getBytes(Charset.forName("windows-1254"));
            exchange.sendResponseHeaders(200, body.length);
            exchange.getResponseBody().write(body);
            exchange.close();
        });
        server.start();
        try {
            when(refereePages.find(CUP)).thenReturn(new RefereePages.Officials("Yusuf Ziya Gündüz", null, null, 376886));
            when(data.markLineupPageCheck(anyInt(), any())).thenReturn(true);
            when(data.squad(3573)).thenReturn(SQUAD);
            TeamLineup away = new TeamLineup("Balıkesirspor", "4-4-2", List.of(), TeamLineup.OFFICIAL, null);

            List<TeamLineup> result = new LineupPages(refereePages, data, "http://127.0.0.1:" + server.getAddress().getPort() + "/?macID=")
                .complete(CUP, List.of(away));

            assertThat(result).extracting(TeamLineup::team).containsExactly("Gaziantep FK", "Balıkesirspor");
            assertThat(result.get(1)).isSameAs(away);
            verify(data).saveLineups(1, result, LineupPages.KEEP_FOR);
        } finally {
            server.stop(0);
        }
    }

    @Test
    void withoutAMatchPageTheKnownLineupsStay() {
        assertThat(new LineupPages(refereePages, data, "https://example.test/").complete(CUP, List.of())).isEmpty();
        verify(data, never()).saveLineups(anyInt(), any(), any());
    }
}

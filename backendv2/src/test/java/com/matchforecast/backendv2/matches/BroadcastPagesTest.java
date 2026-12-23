package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.LocalDateTime;
import java.time.OffsetDateTime;
import java.util.List;
import java.util.Map;

import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;

/**
 * Kanallar yayıncıların kendi sayfalarından: Türkiye Kupası (A Spor) ve beIN SPORTS ligleri (v1'deki BroadcastPagesTests).
 */
class BroadcastPagesTest {

    private static final String PAGE = frame("23 Aralık 2026", "GALATASARAY", "MUS 1984 MUSSPOR", "ATV")
        + frame("23 Aralık 2026", "MİSİRLİ.COM.TR KARAG&#220;MR&#220;K", "&#199;AYKUR RİZESPOR", "A Spor")
        + frame("24 Aralık 2026", "BEŞİKTAŞ", "ESKİŞEHİRSPOR", "A Haber")
        + frame("24 Aralık 2026", "G&#214;ZTEPE", "ARCA &#199;ORUM FK", null);

    private static String frame(String date, String home, String away, String channel) {
        String logo = channel == null ? "" : "<img class=\"lazyload\" src=\"i.gif\" data-src=\"x.png\" alt=\"" + channel + "\" title=\"" + channel + "\">";

        return """
            <div class="fixFrame view-10" match-id="1"><div class="info">%s<br>&#199;arşamba</div><div class="hour">20:30</div>
            <div class="channel">%s</div>
            <a><img alt="x"> <span class="team">%s</span> </a><a><img alt="y"> <span class="team">%s</span> </a></div>
            """.formatted(date, logo, home, away);
    }

    private static MatchSummary cup(int id, String home, String away, int day, String league) {
        return new MatchSummary(id, OffsetDateTime.parse("2026-12-" + day + "T20:30:00+03:00"), league, "Turkey", home, away, "NS", null, null, null, null, null,
            1, 2, null, null, null, null, null, 206, 2026, null);
    }

    @Test
    void readsKickoffTeamsAndChannelAndSkipsRowsWithoutChannel() {
        List<BroadcastPages.Listing> fixtures = BroadcastPages.parseCup(PAGE);

        assertThat(fixtures).hasSize(3);
        assertThat(fixtures.get(1)).isEqualTo(new BroadcastPages.Listing(BroadcastPages.TURKISH_CUP, LocalDateTime.of(2026, 12, 23, 20, 30),
            "MİSİRLİ.COM.TR KARAGÜMRÜK", "ÇAYKUR RİZESPOR", "A Spor"));
        assertThat(BroadcastPages.parseCup("<html>bakım</html>")).isEmpty();
        assertThat(BroadcastPages.parseCup(null)).isEmpty();
        assertThat(BroadcastPages.parseLeagues(null)).isEmpty();
    }

    @Test
    void matchesByDayAndTeamNamesAndOnlyTheCup() {
        Map<Integer, String> channels = BroadcastPages.match(BroadcastPages.parseCup(PAGE), List.of(
            cup(1, "Galatasaray", "Muş Spor Kulübü", 23, "Cup"),
            cup(2, "Fatih Karagümrük", "Rizespor", 23, "Cup"),
            cup(3, "Beşiktaş", "Eskişehirspor", 24, "Cup"),
            // Beşiktaş'ın sayfadaki maçı başka gün.
            cup(4, "Beşiktaş", "Sivasspor", 23, "Cup"),
            cup(5, "Galatasaray", "Rizespor", 23, "Süper Lig")));

        assertThat(channels).containsExactlyInAnyOrderEntriesOf(Map.of(1, "ATV", 2, "A Spor", 3, "A Haber"));
    }

    private static final String LEAGUE_PAGE = """
        <script>var x = "18:00 | A - B | C";</script><div><p>Futbol, basketbol ...<br />
        &nbsp;<br />
        <strong><span style="color: #ff0000;">PREMIER LEAGUE - (17. HAFTA)</span></strong></p>
        <p><strong>26 Aralık 2026 Cumartesi</strong></p>
        <p>18:00 | FULHAM - BRIGHTON &amp; HOVE ALBION | beIN SPORTS 4</p>
        <p><strong>27 Aralık 2026 Pazar</strong></p>
        <p>19:30 | MANCHESTER UNITED - NOTTINGHAM FOREST | beIN SPORTS 3 - 4K</p>
        <p>PREMIER LEAGUE EXTRA - (17. HAFTA)</p><p>27 Aralık 2026 Pazar</p>
        <p>19:30 | MANCHESTER UNITED - NOTTINGHAM FOREST | beIN CONNECT</p>
        <p>TRENDYOL S&Uuml;PER LİG - (17. HAFTA)</p><p>26 Aralık 2026 Cumartesi</p>
        <p>20:00 | BEŞİKTAŞ - KOCAELİSPOR | beIN SPORTS 1 &amp; beIN SPORTS HABER</p>
        <p>TRENDYOL 1. LİG - (19. HAFTA)</p><p>26 Aralık 2026 Cumartesi</p>
        <p>13:30 | BODRUM FK - SARIYER (beIN SPORTS 2 - 4K)</p>
        <p>LIGA PORTUGAL - (16. HAFTA)</p><p>28 Aralık 2026 Pazartesi</p>
        <p>21:00 | VITORIA SC - SC BRAGA | beIN SPORTS 3</p>
        <p>LIGUE 1 - (17. HAFTA)</p><p>26 Aralık 2026 Cumartesi</p>
        <p>23:00 | PARIS SAINT-GERMAIN - OGC NICE | beIN SPORTS MAX 1</p>
        <p>EFL CHAMPIONSHIP - (23. HAFTA)</p><p>26 Aralık 2026 Cumartesi</p>
        <p>15:30 | WREXHAM - LEICESTER CITY | beIN SPORTS 5</p>
        <p>TÜRKİYE SİGORTA BASKETBOL SÜPER LİGİ - (13. HAFTA)</p><p>26 Aralık 2026 Cumartesi</p>
        <p>17:00 | TRABZONSPOR - GÖZTEPE | beIN SPORTS 5</p>
        <p>STARLIGUE - (15. HAFTA)</p><p>26 Aralık 2026 Cumartesi</p>
        <p>22:00 | PARIS SAINT-GERMAIN HANDBALL - NIMES | beIN SPORTS 5</p></div>
        """;

    private static MatchSummary league(int id, String country, String league, String home, String away, String kickoff) {
        return new MatchSummary(id, OffsetDateTime.parse("2026-12-" + kickoff + ":00+03:00"), league, country, home, away, "NS", null, null, null, null, null,
            1, 2, null, null, null, null, null, 39, 2026, null);
    }

    // beIN SPORTS'un haftalık listesi: aynı kulübün basketbol maçı ve "EXTRA" bölümü karışmaz.
    @Test
    void leaguesAreMatchedByCompetitionDayAndTeams() {
        List<BroadcastPages.Listing> listings = BroadcastPages.parseLeagues(LEAGUE_PAGE);
        assertThat(listings).hasSize(7);

        Map<Integer, String> channels = BroadcastPages.match(listings, List.of(
            league(1, "England", "Premier League", "Manchester United", "Nottingham Forest", "27T19:30"),
            league(2, "England", "Premier League", "Fulham", "Brighton", "26T18:00"),
            league(3, "Turkey", "Süper Lig", "Beşiktaş", "Kocaelispor", "26T20:00"),
            league(4, "Turkey", "1. Lig", "Bodrum FK", "Sarıyer", "26T13:30"),
            // Yalnızca Braga tanınır, saat aynı.
            league(5, "Portugal", "Primeira Liga", "Guimaraes", "Braga", "28T21:00"),
            league(6, "France", "Ligue 1", "Paris Saint Germain", "Nice", "26T23:00"),
            // Tek takım, saat farklı; başka ülke; yalnızca basketbolda var.
            league(7, "England", "Premier League", "Everton", "Brighton", "26T21:00"),
            league(8, "Russia", "Premier League", "Fulham", "Brighton", "26T18:00"),
            league(9, "Turkey", "Süper Lig", "Trabzonspor", "Göztepe", "26T17:00")));

        assertThat(channels).containsExactlyInAnyOrderEntriesOf(Map.of(1, "beIN SPORTS 3", 2, "beIN SPORTS 4", 3, "beIN SPORTS 1, beIN SPORTS HABER",
            4, "beIN SPORTS 2", 5, "beIN SPORTS 3", 6, "beIN SPORTS MAX 1"));
    }
}

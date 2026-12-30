package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.Mockito.mock;

import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.config.ApiFootballProperties;
import com.matchforecast.backendv2.jobs.PopularLeagues;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import org.springframework.mock.web.MockHttpServletRequest;

/**
 * Önbellek süresi, gece yarısını geçen maç ve misafir kurallarının v1 ile aynı olduğunu sınar.
 */
class MatchRulesTest {

    private static final OffsetDateTime NOW = OffsetDateTime.parse("2026-12-19T18:00:00+03:00");

    private final MatchProvider provider = new MatchProvider(mock(ApiFootballClient.class), mock(V2Cache.class),
        new ApiFootballProperties("https://v3.football.api-sports.io/", "key", "Europe/Istanbul", "", 30), Clock.systemUTC());

    @Test
    void cacheTtlFollowsMatchState() {
        assertThat(provider.matchCacheTtl(match("FT", NOW.minusHours(3), "Turkey", "Süper Lig"), NOW)).isEqualTo(Duration.ofMinutes(30));
        assertThat(provider.matchCacheTtl(match("2H", NOW.minusMinutes(70), "Turkey", "Süper Lig"), NOW)).isEqualTo(Duration.ofMinutes(1));
        assertThat(provider.matchCacheTtl(match("NS", NOW.plusMinutes(10), "Turkey", "Süper Lig"), NOW)).isEqualTo(Duration.ofMinutes(10));
        assertThat(provider.matchCacheTtl(match("NS", NOW.plusHours(5), "Turkey", "Süper Lig"), NOW)).isEqualTo(Duration.ofMinutes(30));
        assertThat(provider.matchCacheTtl(match("NS", NOW.minusMinutes(2), "Turkey", "Süper Lig"), NOW)).isEqualTo(Duration.ofMinutes(1));
    }

    @Test
    void carryOverKeepsOnlyRunningMatchesFromYesterday() {
        OffsetDateTime night = OffsetDateTime.parse("2026-12-20T00:30:00+03:00");

        assertThat(MatchProvider.isCarriedOver(match("2H", night.minusMinutes(80), "Spain", "La Liga"), night)).isTrue();
        assertThat(MatchProvider.isCarriedOver(match("FT", night.minusHours(2), "Spain", "La Liga"), night)).isFalse();
        assertThat(MatchProvider.isCarriedOver(match("NS", night.minusHours(4), "Spain", "La Liga"), night)).isFalse();
    }

    /**
     * Misafirin ligi ve arayüzün varsayılan dili ülkeye göre seçilir; başlığa yalnızca Cloudflare'e güveniliyorsa bakılır (v1'deki GuestAccessIntegrationTests).
     */
    @ParameterizedTest
    @CsvSource(nullValues = "null", value = {
        "GB,true,en,England / Premier League", "DE,true,de,Germany / Bundesliga", "AT,true,en,England / Premier League",
        "TR,true,tr,Turkey / Süper Lig", "XX,true,null,Turkey / Süper Lig", "DE,false,null,Turkey / Süper Lig", "null,true,null,Turkey / Süper Lig"})
    void leagueAndLanguageFollowTheCountry(String country, boolean trusted, String language, String league) {
        MockHttpServletRequest request = new MockHttpServletRequest();
        if (country != null) {
            request.addHeader("CF-IPCountry", country);
        }

        assertThat(MatchAccess.defaultLang(request, trusted)).isEqualTo(language);
        assertThat(MatchAccess.guestLeague(request, trusted).key()).isEqualTo(league);
    }

    @Test
    void guestSeesOnlyTheirLeagueToday() {
        GuestLeague bundesliga = GuestLeague.BY_COUNTRY.get("DE");
        List<MatchSummary> matches = List.of(match("NS", NOW, "Turkey", "Süper Lig"), match("NS", NOW, "Germany", "Bundesliga"),
            match("NS", NOW, "Austria", "Bundesliga"));

        assertThat(MatchAccess.filterForGuest(matches, GuestLeague.HOME)).extracting(MatchSummary::league).containsExactly("Süper Lig");
        assertThat(MatchAccess.filterForGuest(matches, bundesliga)).extracting(MatchSummary::country).containsExactly("Germany");
        assertThat(MatchAccess.isGuestAllowedToday(matches.get(0), GuestLeague.HOME, LocalDate.of(2026, 12, 20))).isFalse();
    }

    /**
     * Gece analizi yalnızca popüler ligleri hazırlar: misafir ligi listede olmazsa misafir hiç hazır analiz görmez.
     */
    @Test
    void guestLeaguesAreAllPopular() {
        assertThat(GuestLeague.BY_COUNTRY.values())
            .allSatisfy(league -> assertThat(PopularLeagues.rank(match("NS", NOW, league.country(), league.league()))).isNotNull());
    }

    /**
     * @param status Durum
     * @param kickoff Başlama
     * @param country Ülke
     * @param league Lig
     * @return Test maçı
     */
    private static MatchSummary match(String status, OffsetDateTime kickoff, String country, String league) {
        return new MatchSummary(1, kickoff, league, country, "A", "B", status, null, null, null, null, null,
            null, null, null, null, null, null, null, null, null, null);
    }
}
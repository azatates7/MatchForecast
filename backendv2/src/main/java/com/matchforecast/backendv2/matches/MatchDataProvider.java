package com.matchforecast.backendv2.matches;

import java.time.Duration;
import java.util.List;
import java.util.Optional;
import java.util.stream.Stream;

import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.config.ApiFootballProperties;
import com.matchforecast.backendv2.matches.MatchData.CachedStandings;
import com.matchforecast.backendv2.matches.MatchData.LeagueStandings;
import com.matchforecast.backendv2.matches.MatchData.MarketOdds;
import com.matchforecast.backendv2.matches.MatchData.TeamLineup;
import com.matchforecast.backendv2.matches.MatchData.TeamNextMatch;
import com.matchforecast.backendv2.matches.MatchData.TeamRecentMatch;
import com.matchforecast.backendv2.matches.MatchDetails.MatchEvent;
import com.matchforecast.backendv2.matches.MatchDetails.MatchStatistics;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.stereotype.Service;

/**
 * Tahmin girdileri (form, sonraki maçlar, puan durumu, resmi 11, oranlar); v1'deki ApiFootballOddsProvider ile aynı önbellek süreleri.
 * Süreler API-Football kotasını korumak içindir: takım ve lig verisi günde birkaç kez değişir, tahmin başına yeniden istenmez.
 * Önbellek "MatchForecastV2:" önekiyle v1'den ayrıdır.
 */
@Service
public class MatchDataProvider {

    // Son maçlar: takım başına günde tek istek; maç bitince form en geç bu süre sonra güncellenir.
    static final Duration RECENT_MATCHES_TTL = Duration.ofHours(24);
    // Resmi 11 maçtan ~1 saat önce açıklanır: varsa 6 saat, yoksa 5 dk sonra tekrar sorulur.
    static final Duration LINEUP_TTL = Duration.ofHours(6);
    static final Duration EMPTY_LINEUP_TTL = Duration.ofMinutes(5);
    static final Duration FINISHED_LINEUP_TTL = Duration.ofHours(24);
    static final Duration EMPTY_FINISHED_LINEUP_TTL = Duration.ofHours(12);
    static final Duration STANDINGS_TTL = Duration.ofMinutes(15);
    private static final Log LOG = LogFactory.getLog(MatchDataProvider.class);

    static final Duration ODDS_TTL = Duration.ofHours(1);
    // Olaylar ve istatistikler: canlıda dakikada en fazla bir istek, bitmiş maçta veri değişmediği için 12 saat (v1 ile aynı).
    static final Duration LIVE_EVENTS_TTL = Duration.ofSeconds(60);
    static final Duration FINISHED_EVENTS_TTL = Duration.ofHours(12);

    private final ApiFootballClient client;
    private final V2Cache cache;
    private final ApiFootballProperties properties;

    /**
     * @param client API-Football istemcisi
     * @param cache V2 önbelleği
     * @param properties API-Football ayarları
     */
    public MatchDataProvider(ApiFootballClient client, V2Cache cache, ApiFootballProperties properties) {
        this.client = client;
        this.cache = cache;
        this.properties = properties;
    }

    /**
     * Takımın son (en çok 10) resmi maçı, en yeni önce.
     *
     * @param teamId Takım numarası
     * @return Maçlar
     */
    public List<TeamRecentMatch> recentMatches(int teamId) {
        String key = "team-recent:" + teamId;
        Optional<TeamRecentMatch[]> cached = cache.get(key, TeamRecentMatch[].class);
        if (cached.isPresent()) {
            return Stream.of(cached.get()).map(match -> match.withKickoffIn(MatchProvider.ISTANBUL)).toList();
        }

        List<TeamRecentMatch> matches = MatchDataParsers.recentMatches(client.lastFixtures(teamId), teamId);
        cache.set(key, matches.toArray(TeamRecentMatch[]::new), RECENT_MATCHES_TTL);

        return matches;
    }

    /**
     * Takımın sonraki (en çok 3) maçı, en yakın önce.
     *
     * @param teamId Takım numarası
     * @return Maçlar
     */
    public List<TeamNextMatch> nextMatches(int teamId) {
        String key = "team-next:" + teamId;
        Optional<TeamNextMatch[]> cached = cache.get(key, TeamNextMatch[].class);
        if (cached.isPresent()) {
            return Stream.of(cached.get()).map(match -> match.withKickoffIn(MatchProvider.ISTANBUL)).toList();
        }

        List<TeamNextMatch> matches = MatchDataParsers.nextMatches(client.nextFixtures(teamId), teamId);
        cache.set(key, matches.toArray(TeamNextMatch[]::new), Duration.ofMinutes(properties.cacheMinutes()));

        return matches;
    }

    /**
     * Maçın resmi 11'leri; açıklanmadıysa boş liste.
     *
     * @param fixtureId Maç numarası
     * @return Kadrolar
     */
    public List<TeamLineup> lineups(int fixtureId) {
        return loadLineups(fixtureId, LINEUP_TTL, EMPTY_LINEUP_TTL);
    }

    /**
     * Bitmiş maçın resmi 11'leri (değişmeyecekleri için uzun önbelleklenir); anahtar lineups ile aynı.
     *
     * @param fixtureId Maç numarası
     * @return Kadrolar
     */
    public List<TeamLineup> finishedLineups(int fixtureId) {
        return loadLineups(fixtureId, FINISHED_LINEUP_TTL, EMPTY_FINISHED_LINEUP_TTL);
    }

    /**
     * Maçın grubunun puan durumu (ligin tüm grupları tek istekte alınır ve önbelleklenir).
     *
     * @param match Maç
     * @return Puan durumu; lig / sezon bilgisi yoksa ya da tablo yoksa null
     */
    public LeagueStandings standings(MatchSummary match) {
        if (match.leagueId() == null || match.season() == null) {
            return null;
        }

        String key = "standings:" + match.leagueId() + ":" + match.season();
        CachedStandings standings = cache.get(key, CachedStandings.class).orElse(null);
        if (standings == null) {
            standings = MatchDataParsers.standingGroups(client.standings(match.leagueId(), match.season()));
            cache.set(key, standings, STANDINGS_TTL);
        }

        return MatchDataParsers.pickGroup(standings, match);
    }

    /**
     * Canlı ya da bitmiş maçın olayları; başlamamış maçta boş liste (istek yapılmaz).
     * Oyuncu değişikliğinde giren / çıkan ayrımı resmi 11'den yapılır; değişiklik yoksa kadro hiç istenmez, kadro alınamazsa varsayılan sıra kullanılır.
     *
     * @param match Maç
     * @return Olaylar
     */
    public List<MatchEvent> events(MatchSummary match) {
        boolean finished = MatchStatus.isFinished(match.status());
        if (!finished && !MatchStatus.isLive(match.status())) {
            return List.of();
        }

        String key = "events:" + match.id();
        Optional<MatchEvent[]> cached = cache.get(key, MatchEvent[].class);
        if (cached.isPresent()) {
            return List.of(cached.get());
        }

        MatchDetails.EventsResponse response = client.events(match.id());
        List<TeamLineup> lineups = List.of();
        if (MatchDetails.hasSubstitution(response)) {
            try {
                lineups = lineups(match.id());
            } catch (RuntimeException ex) {
                LOG.warn("Lineups for fixture " + match.id() + " could not be loaded; substitutions use the default order: " + ex.getMessage());
            }
        }

        List<MatchEvent> events = MatchDetails.events(response, match, lineups);
        cache.set(key, events.toArray(MatchEvent[]::new), finished ? FINISHED_EVENTS_TTL : LIVE_EVENTS_TTL);

        return events;
    }

    /**
     * Canlı ya da bitmiş maçın takım istatistikleri; başlamamış maçta ya da veri yoksa null.
     *
     * @param match Maç
     * @return İstatistikler
     */
    public MatchStatistics statistics(MatchSummary match) {
        boolean finished = MatchStatus.isFinished(match.status());
        if (!finished && !MatchStatus.isLive(match.status())) {
            return null;
        }

        String key = "statistics:" + match.id();
        Optional<MatchStatistics> cached = cache.get(key, MatchStatistics.class);
        if (cached.isPresent()) {
            return cached.get();
        }

        MatchStatistics statistics = MatchDetails.statistics(client.statistics(match.id()), match);
        if (statistics != null) {
            cache.set(key, statistics, finished ? FINISHED_EVENTS_TTL : LIVE_EVENTS_TTL);
        }

        return statistics;
    }

    /**
     * Maçın bahis oranları; "oran yok" sonucu da önbelleklenir (aynı maç için tekrar sorulmaz).
     *
     * @param fixtureId Maç numarası
     * @return Oranlar; yoksa null
     */
    public MarketOdds marketOdds(int fixtureId) {
        String key = "odds:" + fixtureId;
        MarketOdds odds = cache.get(key, MarketOdds.class).orElse(null);
        if (odds == null) {
            odds = MatchDataParsers.marketOdds(client.odds(fixtureId));
            cache.set(key, odds, ODDS_TTL);
        }

        return odds.bookmakers() == 0 ? null : odds;
    }

    /**
     * @param fixtureId Maç numarası
     * @param ttl Kadro varsa süre
     * @param emptyTtl Kadro yoksa süre
     * @return Kadrolar
     */
    private List<TeamLineup> loadLineups(int fixtureId, Duration ttl, Duration emptyTtl) {
        String key = "lineups:" + fixtureId;
        Optional<TeamLineup[]> cached = cache.get(key, TeamLineup[].class);
        if (cached.isPresent()) {
            return List.of(cached.get());
        }

        List<TeamLineup> lineups = MatchDataParsers.lineups(client.lineups(fixtureId));
        cache.set(key, lineups.toArray(TeamLineup[]::new), lineups.isEmpty() ? emptyTtl : ttl);

        return lineups;
    }
}
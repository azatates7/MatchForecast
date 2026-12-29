package com.matchforecast.backendv2.matches;

import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.locks.ReentrantLock;
import java.util.stream.Collectors;
import java.util.stream.Stream;

import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.config.ApiFootballProperties;
import com.matchforecast.backendv2.matches.MatchDetails.MatchXg;
import com.matchforecast.backendv2.models.common.match.CachedStandings;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MarketOdds;
import com.matchforecast.backendv2.models.common.match.MatchEvent;
import com.matchforecast.backendv2.models.common.match.MatchPlayerRatings;
import com.matchforecast.backendv2.models.common.match.MatchStatistics;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.PlayerRating;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.referees.RefereeRecords;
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
    // Oyuncu puanları: canlıda 3 dk, puan yoksa 15 dk, bitmiş maçta 12 saat.
    static final Duration LIVE_RATINGS_TTL = Duration.ofMinutes(3);
    static final Duration EMPTY_RATINGS_TTL = Duration.ofMinutes(15);
    // Oyuncu adları ve teknik direktör kaydı (v1 ile aynı süreler).
    static final Duration PLAYER_NAMES_TTL = Duration.ofDays(7);
    static final Duration EMPTY_PLAYER_NAMES_TTL = Duration.ofDays(1);
    static final Duration COACH_TTL = Duration.ofDays(1);
    static final int PLAYER_NAME_PAGES = 4;
    // Hakem özeti: ligin sezon maçları 12 saat, bitmiş maçın kart / penaltı sayıları 30 gün (değişmez).
    static final Duration SEASON_FIXTURES_TTL = Duration.ofHours(12);
    static final Duration DISCIPLINE_TTL = Duration.ofDays(30);
    static final int MAX_FIXTURE_IDS = 20;
    // Biten maçın xG'si değişmez; sağlayıcı henüz vermediyse daha kısa süre sonra yeniden sorulur.
    static final Duration MATCH_XG_TTL = Duration.ofDays(120);
    static final Duration MISSING_MATCH_XG_TTL = Duration.ofDays(7);
    static final Duration PLAYER_SEASON_TTL = Duration.ofHours(12);
    static final Duration EMPTY_PLAYER_SEASON_TTL = Duration.ofDays(1);

    // Maç istatistikleri bu süreden sonra hâlâ yoksa sağlayıcı o maçta vermiyor sayılır.
    static final Duration STATS_SETTLE_TIME = Duration.ofDays(3);

    private static final Log LOG = LogFactory.getLog(MatchDataProvider.class);

    // Kadro 7 gün, maça özel eksikler 24 saat; boşlar daha kısa (v1 ile aynı).
    static final Duration SQUAD_TTL = Duration.ofDays(7);
    static final Duration EMPTY_SQUAD_TTL = Duration.ofDays(1);
    static final Duration INJURIES_TTL = Duration.ofHours(24);
    static final Duration EMPTY_INJURIES_TTL = Duration.ofHours(12);

    static final Duration ODDS_TTL = Duration.ofHours(1);
    // Olaylar ve istatistikler: canlıda dakikada en fazla bir istek, bitmiş maçta veri değişmediği için 12 saat (v1 ile aynı).
    static final Duration LIVE_EVENTS_TTL = Duration.ofSeconds(60);
    static final Duration FINISHED_EVENTS_TTL = Duration.ofHours(12);

    private final ApiFootballClient client;
    private final V2Cache cache;
    private final ApiFootballProperties properties;
    private final Clock clock;
    // Aynı lig için aynı anda tek istatistik yüklemesi.
    private final ConcurrentHashMap<String, ReentrantLock> seasonStatsLocks = new ConcurrentHashMap<>();

    /**
     * @param client API-Football istemcisi
     * @param cache V2 önbelleği
     * @param properties API-Football ayarları
     * @param clock Saat
     */
    public MatchDataProvider(ApiFootballClient client, V2Cache cache, ApiFootballProperties properties, Clock clock) {
        this.client = client;
        this.cache = cache;
        this.properties = properties;
        this.clock = clock;
    }

    /**
     * Takımın son (en çok 20) resmi maçı, en yeni önce.
     *
     * @param teamId Takım numarası
     * @return Maçlar
     */
    public List<TeamRecentMatch> recentMatches(int teamId) {
        // V4: stat adı (tarafsız saha tespiti için); önceki kayıtlarda yok.
        String key = "team-recent:v4:" + teamId;
        Optional<TeamRecentMatch[]> cached = cache.get(key, TeamRecentMatch[].class);
        if (cached.isPresent()) {
            return Stream.of(cached.get()).map(match -> match.withKickoffIn(MatchProvider.ISTANBUL)).toList();
        }

        List<TeamRecentMatch> matches = MatchDataParsers.recentMatches(client.lastFixtures(teamId), teamId);
        cache.set(key, matches.toArray(TeamRecentMatch[]::new), RECENT_MATCHES_TTL);

        return matches;
    }

    /**
     * İki takımın aradaki son (en çok 10) resmi maçı, ev sahibinin gözünden, en yeni önce.
     *
     * @param homeTeamId Ev sahibi
     * @param awayTeamId Deplasman takımı
     * @return Maçlar
     */
    public List<TeamRecentMatch> headToHead(int homeTeamId, int awayTeamId) {
        String key = "head-to-head:" + homeTeamId + ":" + awayTeamId;
        Optional<TeamRecentMatch[]> cached = cache.get(key, TeamRecentMatch[].class);
        if (cached.isPresent()) {
            return Stream.of(cached.get()).map(match -> match.withKickoffIn(MatchProvider.ISTANBUL)).toList();
        }

        List<TeamRecentMatch> matches = MatchDataParsers.recentMatches(client.headToHead(homeTeamId, awayTeamId), homeTeamId);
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
     * Başka kaynaktan (TFF maç sayfası) bulunan resmi 11'leri kadro önbelleğine yazar; lineups ve finishedLineups bunları döner.
     *
     * @param fixtureId Maç numarası
     * @param lineups Kadrolar
     * @param ttl Süre; dolunca yine API-Football'a sorulur
     */
    public void saveLineups(int fixtureId, List<TeamLineup> lineups, Duration ttl) {
        cache.set("lineups:v2:" + fixtureId, lineups.toArray(TeamLineup[]::new), ttl);
    }

    /**
     * Maçın TFF sayfasına bakılacağını işaretler.
     *
     * @param fixtureId Maç numarası
     * @param interval İki bakış arasındaki en kısa süre
     * @return Bu süre içinde bakılmadıysa true
     */
    public boolean markLineupPageCheck(int fixtureId, Duration interval) {
        String key = "lineup-page:checked:" + fixtureId;
        if (cache.get(key, Boolean.class).isPresent()) {
            return false;
        }

        cache.set(key, true, interval);

        return true;
    }

    /**
     * Takımın güncel kadrosu.
     *
     * @param teamId Takım numarası
     * @return Oyuncular (playerId her zaman dolu)
     */
    public List<LineupPlayer> squad(int teamId) {
        String key = "squad:" + teamId;
        Optional<LineupPlayer[]> cached = cache.get(key, LineupPlayer[].class);
        if (cached.isPresent()) {
            return List.of(cached.get());
        }

        List<LineupPlayer> squad = Squads.squad(client.squad(teamId));
        cache.set(key, squad.toArray(LineupPlayer[]::new), squad.isEmpty() ? EMPTY_SQUAD_TTL : SQUAD_TTL);

        return squad;
    }

    /**
     * Maça özel eksik oyuncular (kulüp ve federasyon açıklamaları).
     *
     * @param fixtureId Maç numarası
     * @return Eksikler
     */
    public List<Squads.FixtureInjury> injuries(int fixtureId) {
        String key = "injuries:" + fixtureId;
        Optional<Squads.FixtureInjury[]> cached = cache.get(key, Squads.FixtureInjury[].class);
        if (cached.isPresent()) {
            return List.of(cached.get());
        }

        List<Squads.FixtureInjury> injuries = Squads.injuries(client.injuries(fixtureId));
        cache.set(key, injuries.toArray(Squads.FixtureInjury[]::new), injuries.isEmpty() ? EMPTY_INJURIES_TTL : INJURIES_TTL);

        return injuries;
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
     * "Bulunamadı" ile "hiç sorulmadı" ayrılsın diye önbellekte sarmalanır.
     *
     * @param ratings Puanlar; yoksa null
     */
    record CachedRatings(MatchPlayerRatings ratings) {
    }

    /**
     * Canlı ya da bitmiş maçta oyuncu puanları; başlamamış maçta ya da puan yoksa null.
     * Sıra ve diziliş resmi 11'den gelir (alınamazsa mevkiye göre); kısaltılmış adlar takımın sezon kadrosundan açılır; değişiklik ve atılma işaretleri maç olaylarından eklenir. Bu yardımcı adımlardan biri başarısız olursa puanlar onsuz döner.
     *
     * @param match Maç
     * @return Puanlar
     */
    public MatchPlayerRatings playerRatings(MatchSummary match) {
        boolean live = MatchStatus.isLive(match.status());
        if (!live && !MatchStatus.isFinished(match.status())) {
            return null;
        }

        String key = "ratings:" + match.id();
        Optional<CachedRatings> cached = cache.get(key, CachedRatings.class);
        if (cached.isPresent()) {
            return cached.get().ratings();
        }

        PlayerRatings.PlayersResponse response = client.players(match.id());
        List<TeamLineup> lineups = List.of();
        try {
            lineups = lineups(match.id());
        } catch (RuntimeException ex) {
            LOG.warn("Lineups for fixture " + match.id() + " could not be loaded; ratings are ordered by position: " + ex.getMessage());
        }

        MatchPlayerRatings ratings = PlayerRatings.parse(response, match, lineups);
        if (ratings != null && match.season() != null) {
            ratings = new MatchPlayerRatings(fullNames(ratings.home(), match.homeTeamId(), match.season()),
                fullNames(ratings.away(), match.awayTeamId(), match.season()), ratings.homeFormation(), ratings.awayFormation());
        }

        if (ratings != null) {
            try {
                ratings = PlayerRatings.applyEvents(ratings, events(match));
            } catch (RuntimeException ex) {
                LOG.warn("Events for fixture " + match.id() + " could not be loaded; substitution marks are skipped: " + ex.getMessage());
            }
        }

        Duration ttl;
        if (live) {
            ttl = LIVE_RATINGS_TTL;
        } else {
            ttl = ratings == null ? EMPTY_RATINGS_TTL : FINISHED_EVENTS_TTL;
        }

        cache.set(key, new CachedRatings(ratings), ttl);

        return ratings;
    }

    private List<PlayerRating> fullNames(List<PlayerRating> players, Integer teamId, int season) {
        if (teamId == null || players.stream().noneMatch(player -> player.playerId() != null)) {
            return players;
        }

        try {
            return PlayerRatings.withFullNames(players, playerNames(teamId, season));
        } catch (RuntimeException ex) {
            LOG.warn("Player names for team " + teamId + " could not be loaded; abbreviated names are kept: " + ex.getMessage());

            return players;
        }
    }

    /**
     * Takımın sezon oyuncularının açılmış adları (en çok 4 sayfa); 7 gün önbellek, boşsa 1 gün.
     *
     * @param teamId Takım
     * @param season Sezon
     * @return Numara => ad
     */
    public Map<Integer, String> playerNames(int teamId, int season) {
        String key = "player-names:" + teamId + ":" + season;
        Optional<PlayerName[]> cached = cache.get(key, PlayerName[].class);
        if (cached.isPresent()) {
            Map<Integer, String> names = new LinkedHashMap<>();
            Stream.of(cached.get()).forEach(name -> names.put(name.id(), name.name()));

            return names;
        }

        Map<Integer, String> names = new LinkedHashMap<>();
        for (int page = 1; page <= PLAYER_NAME_PAGES; page++) {
            PlayerRatings.SquadPlayersResponse response = client.squadPlayers(teamId, season, page);
            PlayerRatings.playerNames(response).forEach(names::putIfAbsent);
            int total = response.paging() == null || response.paging().total() == null ? 1 : response.paging().total();
            if (page >= total) {
                break;
            }
        }

        cache.set(key, names.entrySet().stream().map(entry -> new PlayerName(entry.getKey(), entry.getValue())).toArray(PlayerName[]::new),
            names.isEmpty() ? EMPTY_PLAYER_NAMES_TTL : PLAYER_NAMES_TTL);

        return names;
    }

    /**
     * @param id Oyuncu numarası
     * @param name Açılmış ad
     */
    record PlayerName(int id, String name) {
    }

    /**
     * Takımın oyuncularının sezon istatistiği (en çok 4 sayfa); 12 saat önbellek, boşsa 1 gün.
     *
     * @param teamId Takım
     * @param season Sezon
     * @return Oyuncular (hiç maçı olmayan oyuncu yok)
     */
    public List<PlayerSeasonStats> playerSeasonStats(int teamId, int season) {
        // V3: penaltı golleri ve kaçan penaltılar.
        String key = "player-season:v3:" + teamId + ":" + season;
        Optional<PlayerSeasonStats[]> cached = cache.get(key, PlayerSeasonStats[].class);
        if (cached.isPresent()) {
            return List.of(cached.get());
        }

        List<PlayerSeasonStats> stats = new ArrayList<>();
        for (int page = 1; page <= PLAYER_NAME_PAGES; page++) {
            PlayerRatings.SquadPlayersResponse response = client.squadPlayers(teamId, season, page);
            stats.addAll(PlayerSeasonStats.parse(response, teamId));
            int total = response.paging() == null || response.paging().total() == null ? 1 : response.paging().total();
            if (page >= total) {
                break;
            }
        }

        cache.set(key, stats.toArray(PlayerSeasonStats[]::new), stats.isEmpty() ? EMPTY_PLAYER_SEASON_TTL : PLAYER_SEASON_TTL);

        return stats;
    }

    /**
     * Bitmiş maçın iki takımının xG'si; maç başına tek istek.
     *
     * @param fixtureId Maç numarası
     * @return XG'ler; istatistik yoksa null
     */
    public MatchXg matchXg(int fixtureId) {
        String key = "match-xg:v2:" + fixtureId;
        Optional<MatchXg> cached = cache.get(key, MatchXg.class);
        if (cached.isPresent()) {
            return cached.get();
        }

        MatchXg xg = MatchDetails.matchXg(client.statistics(fixtureId));
        if (xg != null) {
            cache.set(key, xg, xg.homeXg() == null || xg.awayXg() == null ? MISSING_MATCH_XG_TTL : MATCH_XG_TTL);
        }

        return xg;
    }

    /**
     * Takımın teknik direktör kaydı (şu anki hoca, göreve başlama günü, ayrılanlar); 1 gün önbellek.
     *
     * @param teamId Takım
     * @return Kayıt
     */
    public Coaches.CoachRecord coachRecord(int teamId) {
        String key = "coach:" + teamId;
        Optional<Coaches.CoachRecord> cached = cache.get(key, Coaches.CoachRecord.class);
        if (cached.isPresent()) {
            return cached.get();
        }

        Coaches.CoachRecord record = Coaches.parseRecord(client.coachs(teamId), teamId);
        cache.set(key, record, COACH_TTL);

        return record;
    }

    /**
     * Ligin sezondaki bitmiş maçları (hakem, takımlar, skor), en yeni önce; lig ve sezon başına 12 saatte tek istek.
     *
     * @param leagueId Lig
     * @param season Sezon
     * @return Maçlar
     */
    public List<RefereeRecords.RefereeFixture> seasonFixtures(int leagueId, int season) {
        // V2: ilk yarı skoru.
        String key = "season-fixtures:v2:" + leagueId + ":" + season;
        Optional<RefereeRecords.RefereeFixture[]> cached = cache.get(key, RefereeRecords.RefereeFixture[].class);
        if (cached.isPresent()) {
            return List.of(cached.get());
        }

        List<RefereeRecords.RefereeFixture> fixtures = RefereeRecords.seasonFixtures(client.seasonFixtures(leagueId, season));
        cache.set(key, fixtures.toArray(RefereeRecords.RefereeFixture[]::new), SEASON_FIXTURES_TTL);

        return fixtures;
    }

    /**
     * Ligin bitmiş maçlarının xG, korner ve sarı kart sayıları (sezon ortalamaları için); v1'deki GetSeasonStatsAsync.
     * - Sezon tek kayıtta saklanır, yalnızca kayıtta olmayan maçlar 20'şerli istenir.
     * - İstatistiği gelmeyen maç boş değerle saklanır; yeni bitmiş maçta (STATS_SETTLE_TIME) saklanmaz, sonra yeniden denenir.
     * - İstek yarıda kesilirse o ana kadar alınanlar saklanır ve döner.
     *
     * @param leagueId Lig
     * @param season Sezon
     * @param fixtures Ligin bitmiş maçları
     * @return Bilinen istatistikler
     */
    public List<FixtureStats> seasonStats(int leagueId, int season, List<RefereeRecords.RefereeFixture> fixtures) {
        String key = "season-stats:" + leagueId + ":" + season;
        ReentrantLock lock = seasonStatsLocks.computeIfAbsent(key, name -> new ReentrantLock());
        lock.lock();
        try {
            Map<Integer, FixtureStats> stats = new LinkedHashMap<>();
            cache.get(key, FixtureStats[].class).ifPresent(cached -> Stream.of(cached).forEach(item -> stats.put(item.fixtureId(), item)));
            Map<Integer, RefereeRecords.RefereeFixture> missing = new LinkedHashMap<>();
            fixtures.stream().filter(fixture -> !stats.containsKey(fixture.fixtureId())).forEach(fixture -> missing.putIfAbsent(fixture.fixtureId(), fixture));
            if (missing.isEmpty()) {
                return List.copyOf(stats.values());
            }

            OffsetDateTime settled = OffsetDateTime.now(clock).minus(STATS_SETTLE_TIME);
            List<Integer> ids = List.copyOf(missing.keySet());
            try {
                for (int start = 0; start < ids.size(); start += MAX_FIXTURE_IDS) {
                    List<Integer> chunk = ids.subList(start, Math.min(ids.size(), start + MAX_FIXTURE_IDS));
                    Map<Integer, FixtureStats> parsed = FixtureStats.parse(client.fixtureStats(chunk)).stream()
                        .collect(Collectors.toMap(FixtureStats::fixtureId, item -> item, (first, second) -> first));
                    for (Integer id : chunk) {
                        FixtureStats found = parsed.get(id);
                        if (found != null) {
                            stats.put(id, found);
                        } else if (missing.get(id).kickoff().isBefore(settled)) {
                            stats.put(id, new FixtureStats(id, null, null, null, null));
                        }
                    }
                }
            } catch (RuntimeException ex) {
                LOG.warn("Season statistics of league " + leagueId + " (" + season + ") are incomplete; continuing with " + stats.size() + " matches: "
                    + ex.getMessage());
            }

            cache.set(key, stats.values().toArray(FixtureStats[]::new), MATCH_XG_TTL);

            return List.copyOf(stats.values());
        } finally {
            lock.unlock();
        }
    }

    /**
     * Bitmiş maçların kart ve penaltı sayıları: önce maç başına önbellek, eksikler 20'şerli tek istekte. Olayı gelmeyen maç önbelleğe yazılmaz.
     *
     * @param fixtureIds Maçlar
     * @return Bulunan sayılar
     */
    public List<RefereeRecords.FixtureDiscipline> discipline(List<Integer> fixtureIds) {
        List<RefereeRecords.FixtureDiscipline> result = new ArrayList<>();
        List<Integer> missing = new ArrayList<>();
        for (Integer id : new LinkedHashSet<>(fixtureIds)) {
            Optional<RefereeRecords.FixtureDiscipline> cached = cache.get("discipline:" + id, RefereeRecords.FixtureDiscipline.class);
            if (cached.isPresent()) {
                result.add(cached.get());
            } else {
                missing.add(id);
            }
        }

        for (int start = 0; start < missing.size(); start += MAX_FIXTURE_IDS) {
            List<Integer> chunk = missing.subList(start, Math.min(missing.size(), start + MAX_FIXTURE_IDS));
            for (RefereeRecords.FixtureDiscipline item : RefereeRecords.discipline(client.fixturesWithEvents(chunk))) {
                cache.set("discipline:" + item.fixtureId(), item, DISCIPLINE_TTL);
                result.add(item);
            }
        }

        return result;
    }

    /**
     * Maçın bahis oranları; "oran yok" sonucu da önbelleklenir (aynı maç için tekrar sorulmaz).
     *
     * @param fixtureId Maç numarası
     * @return Oranlar; yoksa null
     */
    public MarketOdds marketOdds(int fixtureId) {
        String key = "odds:v2:" + fixtureId;
        MarketOdds odds = cache.get(key, MarketOdds.class).orElse(null);
        if (odds == null) {
            odds = MatchDataParsers.marketOdds(client.odds(fixtureId));
            cache.set(key, odds, ODDS_TTL);
        }

        return odds.bookmakers() == 0 ? null : odds;
    }

    /**
     * Oran önbelleğini siler; maç öncesi yenilemede resmi 11 sonrası güncel oran alınsın diye.
     *
     * @param fixtureId Maç numarası
     */
    public void evictMarketOdds(int fixtureId) {
        cache.delete("odds:v2:" + fixtureId);
    }

    /**
     * Maçın tahmin girdilerini önbellekten siler; "Yeniden analiz et" verileri API-Football'dan taze alsın diye (v1'deki EvictMatchInputsAsync ve EvictTeamInputsAsync).
     * Canlı akış anahtarları (istatistik, olaylar, oyuncu puanları) bırakılır.
     *
     * @param match Maç
     */
    public void evictInputs(MatchSummary match) {
        evictMarketOdds(match.id());
        cache.delete("lineups:v2:" + match.id());
        cache.delete("injuries:" + match.id());
        for (Integer teamId : new Integer[] {match.homeTeamId(), match.awayTeamId()}) {
            if (teamId == null) {
                continue;
            }

            cache.delete("team-recent:v4:" + teamId);
            cache.delete("team-next:" + teamId);
            cache.delete("squad:" + teamId);
            cache.delete("coach:" + teamId);
            if (match.season() != null) {
                cache.delete("player-season:v3:" + teamId + ":" + match.season());
            }
        }

        if (match.homeTeamId() != null && match.awayTeamId() != null) {
            cache.delete("head-to-head:" + match.homeTeamId() + ":" + match.awayTeamId());
        }

        if (match.leagueId() != null && match.season() != null) {
            cache.delete("standings:" + match.leagueId() + ":" + match.season());
            cache.delete("season-fixtures:v2:" + match.leagueId() + ":" + match.season());
        }
    }

    /**
     * @param fixtureId Maç numarası
     * @param ttl Kadro varsa süre
     * @param emptyTtl Kadro yoksa ya da yalnızca bir takımınki geldiyse süre (ikincisi sonradan eklenir)
     * @return Kadrolar
     */
    private List<TeamLineup> loadLineups(int fixtureId, Duration ttl, Duration emptyTtl) {
        // V2: yedekler (substitutes); önceki kayıtlarda yok.
        String key = "lineups:v2:" + fixtureId;
        Optional<TeamLineup[]> cached = cache.get(key, TeamLineup[].class);
        if (cached.isPresent()) {
            return List.of(cached.get());
        }

        List<TeamLineup> lineups = MatchDataParsers.lineups(client.lineups(fixtureId));
        cache.set(key, lineups.toArray(TeamLineup[]::new), lineups.size() < 2 ? emptyTtl : ttl);

        return lineups;
    }
}
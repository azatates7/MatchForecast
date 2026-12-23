package com.matchforecast.backendv2.forecasts;

import java.time.OffsetDateTime;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.GoalBaseline;
import com.matchforecast.backendv2.forecasts.engine.LeagueStrength;
import com.matchforecast.backendv2.forecasts.engine.SeasonRatings;
import com.matchforecast.backendv2.matches.FixtureStats;
import com.matchforecast.backendv2.matches.MatchDataParsers;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.RecentForms;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.referees.RefereeRecords.RefereeFixture;

/**
 * SeasonRatings için ligin maçlarını ve istatistiklerini API-Football'dan yükler; v1'deki SeasonRatingsLoader ile aynı kurallar.
 * - Lig maçı: ligin bu ve önceki sezonu. Maç istatistikleri 20'şerli isteklerle bir kez alınıp saklanır (lig başına ilk seferde en çok ~40 istek, sonra günde 1-2).
 * - Kupa / Avrupa maçı: iki takımın kendi ligi, son lig maçından bulunur; istatistik istenmez.
 * - Kupada aynı üst ligden iki takım: ligin xG'si varsa lig maçındaki hesap (gol, xG, Elo) kullanılır, yoksa yine yalnızca Elo.
 */
public final class SeasonRatingsLoader {

    // API-Football'da uluslararası turnuvaların ülkesi.
    private static final String INTERNATIONAL = "World";

    private SeasonRatingsLoader() {
    }

    /**
     * Maçın veriye dayalı beklentisi.
     *
     * @param data Maç verileri
     * @param match Maç
     * @param homeRecent Ev sahibinin son maçları (kendi ligi için)
     * @param awayRecent Deplasman takımının son maçları (kendi ligi için)
     * @param options Tahmin ayarları
     * @return Beklenti; veri yetersizse null
     */
    public static GoalBaseline load(MatchDataProvider data, MatchSummary match, List<TeamRecentMatch> homeRecent, List<TeamRecentMatch> awayRecent,
                                    ForecastProperties options) {
        if (match.leagueId() == null || match.season() == null) {
            return null;
        }

        if (!INTERNATIONAL.equals(match.country()) && !Boolean.FALSE.equals(MatchDataParsers.isLeagueRound(match.round()))) {
            return leagueBaseline(data, match, match.leagueId(), options);
        }

        TeamRecentMatch homeLast = RecentForms.lastLeagueMatch(homeRecent, match.kickoff());
        TeamRecentMatch awayLast = RecentForms.lastLeagueMatch(awayRecent, match.kickoff());
        if (sameTopLeague(match, homeLast, awayLast)) {
            GoalBaseline sameLeague = leagueBaseline(data, match, homeLast.leagueId(), options);
            if (sameLeague != null && sameLeague.usesXg()) {
                // Korner, kart ve ilk yarı yalnızca lig maçlarında ölçüldü, kupada kullanılmaz.
                return new GoalBaseline(sameLeague.home(), sameLeague.away(), sameLeague.leagueHome(), sameLeague.leagueAway(), sameLeague.leagueMatches(),
                    sameLeague.source(), sameLeague.homeElo(), sameLeague.awayElo(), true, null, null, null, false);
            }
        }

        Double home = rating(data, match.homeTeamId(), homeLast, match.kickoff());
        Double away = rating(data, match.awayTeamId(), awayLast, match.kickoff());

        return home == null || away == null ? null : SeasonRatings.forCup(home, away);
    }

    // İki takım bu sezon aynı üst ligde mi ? Alt liglerde xG olmadığı için istatistikleri boşuna istenmez.
    private static boolean sameTopLeague(MatchSummary match, TeamRecentMatch home, TeamRecentMatch away) {
        return home != null && away != null && home.leagueId().equals(away.leagueId()) && home.season().equals(match.season())
            && away.season().equals(match.season()) && LeagueStrength.isTop(home.leagueId());
    }

    // Ligin bu ve önceki sezon maçlarından beklenti (SeasonRatings.forLeague).
    private static GoalBaseline leagueBaseline(MatchDataProvider data, MatchSummary match, int league, ForecastProperties options) {
        List<RefereeFixture> current = data.seasonFixtures(league, match.season());
        List<RefereeFixture> previous = data.seasonFixtures(league, match.season() - 1);
        Map<Integer, FixtureStats> stats = new HashMap<>();
        addStats(stats, data, league, match.season() - 1, previous);
        addStats(stats, data, league, match.season(), current);

        return SeasonRatings.forLeague(match, current, previous, stats, options);
    }

    private static void addStats(Map<Integer, FixtureStats> stats, MatchDataProvider data, int league, int season, List<RefereeFixture> fixtures) {
        if (!fixtures.isEmpty()) {
            data.seasonStats(league, season, fixtures).forEach(stat -> stats.put(stat.fixtureId(), stat));
        }
    }

    // Takımın kendi ligindeki Elo'su + lig farkı; ligi bilinmiyorsa null.
    private static Double rating(MatchDataProvider data, Integer teamId, TeamRecentMatch last, OffsetDateTime kickoff) {
        Double offset = teamId == null || last == null ? null : LeagueStrength.offset(last.leagueId());
        if (offset == null) {
            return null;
        }

        Double rating = SeasonRatings.elo(data.seasonFixtures(last.leagueId(), last.season()), data.seasonFixtures(last.leagueId(), last.season() - 1),
            kickoff).get(teamId);

        return rating == null ? null : Double.valueOf(rating + offset);
    }
}

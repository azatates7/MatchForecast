package com.matchforecast.backendv2.forecasts.engine;

import java.time.OffsetDateTime;
import java.util.Comparator;
import java.util.List;
import java.util.function.IntFunction;

import com.matchforecast.backendv2.matches.MatchDetails.MatchXg;
import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.SetPieceStrength;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;

/**
 * Takımın duran top verisi: son 5 maçta kullandığı ve verdiği korner (xG ile aynı istatistik cevabından, ek istek yok) ve bu sezonki penaltı golleri; v1'deki SetPieces.
 * API-Football duran toptan atılan golü ayrı vermez. Yalnızca bilgidir, sayıya katılmaz (ölçüm docs/forecast-model.md'de).
 */
public final class SetPieces {

    private static final int MIN_MATCHES = 3;
    private static final double HIGH_CORNERS = 6;
    private static final double LOW_CORNERS = 4;

    private SetPieces() {
    }

    /**
     * Takımın duran top satırı.
     *
     * @param side Takım
     * @param before Bu andan önce oynanmış maçlar sayılır
     * @param load Maç numarasından iki takımın istatistiğini getirir (alınamazsa null)
     * @return Satır; ne korner ne oyuncu verisi varsa null
     */
    public static SetPieceStrength of(InsightSide side, OffsetDateTime before, IntFunction<MatchXg> load) {
        List<TeamRecentMatch> window = side.recent().stream()
            .filter(m -> m.fixtureId() > 0 && m.kickoff().isBefore(before))
            .sorted(Comparator.comparing(TeamRecentMatch::kickoff).reversed())
            .limit(RecentXg.WINDOW)
            .toList();
        int own = 0;
        int other = 0;
        int count = 0;
        for (TeamRecentMatch match : window) {
            MatchXg stats = load.apply(match.fixtureId());
            if (stats == null || stats.homeCorners() == null || stats.awayCorners() == null || side.teamId() == null
                || (stats.homeTeamId() != side.teamId() && stats.awayTeamId() != side.teamId())) {
                continue;
            }

            boolean isHome = stats.homeTeamId() == side.teamId();
            own += isHome ? stats.homeCorners() : stats.awayCorners();
            other += isHome ? stats.awayCorners() : stats.homeCorners();
            count++;
        }

        int penalties = side.players().stream().mapToInt(PlayerSeasonStats::penaltiesScored).sum();
        if (count < MIN_MATCHES) {
            return side.players().isEmpty() ? null : new SetPieceStrength(side.team(), null, null, 0, penalties, null);
        }

        double average = PoissonMath.round(own / (double) count, 1);

        return new SetPieceStrength(side.team(), average, PoissonMath.round(other / (double) count, 1), count, penalties,
            average >= HIGH_CORNERS ? MatchInsights.HIGH : average < LOW_CORNERS ? MatchInsights.LOW : MatchInsights.MEDIUM);
    }
}

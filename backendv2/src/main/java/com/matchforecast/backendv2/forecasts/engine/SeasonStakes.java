package com.matchforecast.backendv2.forecasts.engine;

import java.util.List;
import java.util.Locale;
import java.util.Objects;
import java.util.stream.Stream;

import com.matchforecast.backendv2.matches.MatchDataParsers;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.TeamStakes;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.StandingRow;

/**
 * Lig maçının takımlar için önemi, puan durumundan: şampiyonluk, üst sıralar, düşme hattı, iddiasız, şampiyon oldu, küme düştü; v1'deki SeasonStakes.
 * Yalnızca çift devreli tek gruplu ligde (en az 16 takım) hesaplanır; sezonun ilk 10 maçında puanlar yakın olduğu için "Early" yazılır.
 * Yalnızca şampiyonluğu garantileyen takım sayıyı değiştirir: rakibinin gol beklentisi CHAMPION_CONCEDE_FACTOR kadar artar (ölçüm v1'de ve docs/forecast-model.md'de).
 */
public final class SeasonStakes {

    public static final String TITLE = "Title";
    public static final String TOP_PLACES = "TopPlaces";
    public static final String RELEGATION = "Relegation";
    public static final String NOTHING = "Nothing";
    public static final String CHAMPION = "Champion";
    public static final String RELEGATED = "Relegated";
    public static final String MID_TABLE = "MidTable";
    public static final String EARLY = "Early";

    public static final String EUROPE = "Europe";
    public static final String PROMOTION = "Promotion";

    // Ölçülen artışın (0,77) yaklaşık 0,4'ü: maç sayısı az olduğu için temkinli tutulur.
    public static final double CHAMPION_CONCEDE_FACTOR = 1.3;

    private static final int MIN_TEAMS = 16;
    private static final int EARLY_MATCHES = 10;
    private static final int LATE_MATCHES = 10;
    private static final int TITLE_GAP = 6;
    private static final int ZONE_GAP = 3;
    private static final List<String> EUROPE_ZONES = List.of("champions league", "europa", "conference");
    private static final List<String> TOP_ZONES = Stream.concat(EUROPE_ZONES.stream(), Stream.of("promotion", "play-off")).toList();

    private SeasonStakes() {
    }

    /**
     * İki takımın durumu.
     *
     * @param match Maç
     * @param standings Ligin puan durumu; yoksa null
     * @return Ev sahibi ve deplasman; hesaplanamıyorsa boş
     */
    public static List<TeamStakes> of(MatchSummary match, LeagueStandings standings) {
        if (standings == null || standings.group() != null || standings.rows().size() < MIN_TEAMS || "World".equals(match.country())
            || !Boolean.TRUE.equals(MatchDataParsers.isLeagueRound(match.round()))) {
            return List.of();
        }

        return Stream.of(row(standings.rows(), match.homeTeamId(), match.homeTeam()), row(standings.rows(), match.awayTeamId(), match.awayTeam()))
            .filter(Objects::nonNull)
            .toList();
    }

    private static TeamStakes row(List<StandingRow> rows, Integer id, String team) {
        StandingRow row = rows.stream().filter(r -> id != null && id.equals(r.teamId())).findFirst()
            .or(() -> rows.stream().filter(r -> team.equalsIgnoreCase(r.team())).findFirst())
            .orElse(null);
        int left = row == null ? 0 : 2 * (rows.size() - 1) - row.played();
        if (left <= 0) {
            return null;
        }

        String kind = kind(rows, row, left);
        int leaderGap = rows.stream().filter(r -> r != row).mapToInt(StandingRow::points).max().orElse(0) - row.points();
        List<StandingRow> top = rows.stream().filter(r -> isTop(r.description())).toList();
        boolean zoned = !top.isEmpty() && top.size() < rows.size();
        boolean inTop = zoned && isTop(row.description());

        return new TeamStakes(team, kind, level(kind, left), row.rank(), left, leaderGap, zoned ? zone(top) : null, zoned ? inTop : null,
            zoned ? topGap(rows, top, row, inTop) : null, TeamForms.relegationMargin(rows, row));
    }

    private static String zone(List<StandingRow> top) {
        boolean europe = top.stream().map(r -> r.description().toLowerCase(Locale.ROOT)).anyMatch(d -> EUROPE_ZONES.stream().anyMatch(d::contains));

        return europe ? EUROPE : PROMOTION;
    }

    // Ekrandaki puan farkı: takım Avrupa / yükselme bölgesindeyse dışındaki en yakın takıma, değilse bölgenin son takımına göre.
    private static int topGap(List<StandingRow> rows, List<StandingRow> top, StandingRow row, boolean inTop) {
        int gap = inTop
            ? row.points() - rows.stream().filter(r -> !isTop(r.description())).mapToInt(StandingRow::points).max().orElse(0)
            : top.stream().mapToInt(StandingRow::points).min().orElse(0) - row.points();

        return Math.max(0, gap);
    }

    private static String kind(List<StandingRow> rows, StandingRow row, int left) {
        int reachable = 3 * left;
        int lead = row.points() - rows.stream().filter(r -> r != row).mapToInt(StandingRow::points).max().orElse(0);
        if (lead > reachable) {
            return CHAMPION;
        }

        Integer margin = TeamForms.relegationMargin(rows, row);
        if (margin != null && margin < -reachable) {
            return RELEGATED;
        }

        if (row.played() < EARLY_MATCHES) {
            return EARLY;
        }

        if (-lead <= Math.min(TITLE_GAP, reachable) && row.rank() <= 3) {
            return TITLE;
        }

        if (margin != null && margin <= ZONE_GAP) {
            return RELEGATION;
        }

        Integer topGap = rows.stream().filter(r -> isTop(r.description())).map(StandingRow::points).min(Integer::compare)
            .map(points -> points - row.points()).orElse(null);
        if (isTop(row.description()) || (topGap != null && topGap <= Math.min(ZONE_GAP, reachable))) {
            return TOP_PLACES;
        }

        return left <= LATE_MATCHES && margin != null && margin > reachable && topGap != null && topGap > reachable ? NOTHING : MID_TABLE;
    }

    // Avrupa kupası, yükselme ya da play-off bölgesi (düşme play-off'u hariç).
    private static boolean isTop(String zone) {
        String lower = zone == null ? "" : zone.toLowerCase(Locale.ROOT);

        return !lower.contains("relegation") && TOP_ZONES.stream().anyMatch(lower::contains);
    }

    private static String level(String kind, int left) {
        return switch (kind) {
            case TITLE, RELEGATION -> MatchInsights.HIGH;
            case TOP_PLACES -> left <= LATE_MATCHES ? MatchInsights.HIGH : MatchInsights.MEDIUM;
            case NOTHING, CHAMPION, RELEGATED -> MatchInsights.LOW;
            default -> MatchInsights.MEDIUM;
        };
    }

    /**
     * Takımın rakibinin gol beklentisinin çarpanı; yalnızca ölçülen üst liglerde.
     *
     * @param stakes İki takımın durumu
     * @param team Takım
     * @param leagueId Maçın ligi
     * @return Takım şampiyonluğu garantilediyse CHAMPION_CONCEDE_FACTOR, değilse 1
     */
    public static double concedeFactor(List<TeamStakes> stakes, String team, Integer leagueId) {
        return leagueId != null && LeagueStrength.isTop(leagueId) && stakes.stream().anyMatch(s -> s.team().equals(team) && CHAMPION.equals(s.kind()))
            ? CHAMPION_CONCEDE_FACTOR : 1;
    }
}

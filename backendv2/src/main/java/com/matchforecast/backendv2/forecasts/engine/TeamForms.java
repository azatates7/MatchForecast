package com.matchforecast.backendv2.forecasts.engine;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.Duration;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.ZoneId;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.Locale;
import java.util.function.Predicate;

import com.matchforecast.backendv2.models.common.forecast.FormStreaks;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.StandingRow;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.models.common.match.VenueRecord;

/**
 * İki takımın form satırlarını API-Football verisinden oluşturur; v1'deki RecentForm, StandingsForm ve SquadValues.Apply ile aynı kurallar.
 * - Son 5 maç: başlama saatine kadar (dahil) oynanmış son 5 maç; dinlenme için bu maçtan önceki son maç.
 * - Sıra, saha ortalamaları ve hedefler: maçın grubunun puan durumundan; takım id ile, yoksa adla bulunur.
 * - Saha formu (yalnızca lig maçları) ve seriler (tüm resmi maçlar) bu maçtan önceki maçlardan hesaplanır.
 * - Sonraki maç, eleme turunda ilk maç ve kadro değeri eklenir.
 * - Eksik oyuncu araştırmasının (Gemini) bulduğu form varsa API verisi onun üzerine yazılır (v1'deki ApplyApiForm): API'nin son maçları varsa son 5 ondan, yoksa araştırmadan; önceki maçın tarihi de API'de yoksa araştırmadan.
 */
public final class TeamForms {

    private static final ZoneId ISTANBUL = ZoneId.of("Europe/Istanbul");

    // Saat farkı / yuvarlama payı: başlama saati aynı maç "bu maç" sayılır.
    private static final Duration SAME_MATCH = Duration.ofMinutes(30);

    // İki ayaklı eşleşmede ilk maç en fazla bu kadar önce oynanmış sayılır.
    private static final Duration FIRST_LEG_WINDOW = Duration.ofDays(60);

    // Seriler en fazla bu kadar maç geriye sayılır.
    private static final int STREAK_MATCHES = 10;

    private static final int VENUE_FORM_MATCHES = 5;

    private TeamForms() {
    }

    /**
     * Ev sahibi önce olmak üzere iki takımın form satırları; verisi olmayan takım listeye girmez.
     *
     * @param match Maç
     * @param homeRecent Ev sahibinin oynanmış maçları
     * @param awayRecent Deplasman takımının oynanmış maçları
     * @param standings Maçın grubunun puan durumu; yoksa null
     * @param homeNext Ev sahibinin sonraki maçları
     * @param awayNext Deplasman takımının sonraki maçları
     * @param homeSquadValue Ev sahibinin kadro değeri; yoksa null
     * @param awaySquadValue Deplasman takımının kadro değeri; yoksa null
     * @return Form satırları
     */
    public static List<TeamForm> build(MatchSummary match, List<TeamRecentMatch> homeRecent, List<TeamRecentMatch> awayRecent,
                                       LeagueStandings standings, List<TeamNextMatch> homeNext, List<TeamNextMatch> awayNext,
                                       Long homeSquadValue, Long awaySquadValue) {
        return build(match, homeRecent, awayRecent, standings, homeNext, awayNext, homeSquadValue, awaySquadValue, null);
    }

    /**
     * Araştırmanın bulduğu formla birleştirerek iki takımın form satırları.
     *
     * @param match Maç
     * @param homeRecent Ev sahibinin oynanmış maçları
     * @param awayRecent Deplasman takımının oynanmış maçları
     * @param standings Maçın grubunun puan durumu; yoksa null
     * @param homeNext Ev sahibinin sonraki maçları
     * @param awayNext Deplasman takımının sonraki maçları
     * @param homeSquadValue Ev sahibinin kadro değeri; yoksa null
     * @param awaySquadValue Deplasman takımının kadro değeri; yoksa null
     * @param researched Eksik oyuncu araştırmasının form satırları; yoksa null
     * @return Form satırları
     */
    public static List<TeamForm> build(MatchSummary match, List<TeamRecentMatch> homeRecent, List<TeamRecentMatch> awayRecent,
                                       LeagueStandings standings, List<TeamNextMatch> homeNext, List<TeamNextMatch> awayNext,
                                       Long homeSquadValue, Long awaySquadValue, List<TeamForm> researched) {
        List<TeamForm> forms = new ArrayList<>();
        TeamForm home = team(match, match.homeTeam(), match.homeTeamId(), true, homeRecent, standings, homeNext, homeSquadValue,
            firstLeg(match, homeRecent), researchedRow(researched, match.homeTeam()));
        TeamForm away = team(match, match.awayTeam(), match.awayTeamId(), false, awayRecent, standings, awayNext, awaySquadValue, null,
            researchedRow(researched, match.awayTeam()));
        if (home != null) {
            forms.add(home);
        }

        if (away != null) {
            forms.add(away);
        }

        return forms;
    }

    private static TeamForm team(MatchSummary match, String team, Integer teamId, boolean isHome, List<TeamRecentMatch> recent,
                                 LeagueStandings standings, List<TeamNextMatch> next, Long squadValue, TeamRecentMatch firstLeg,
                                 TeamForm base) {
        OffsetDateTime kickoff = match.kickoff();
        List<TeamRecentMatch> upToMatch = recent.stream()
            .filter(m -> !m.kickoff().isAfter(kickoff.plus(SAME_MATCH)))
            .sorted(Comparator.comparing(TeamRecentMatch::kickoff).reversed())
            .toList();
        StandingRow row = row(standings, team, teamId);
        boolean hasApiData = !upToMatch.isEmpty() || row != null;
        if (!hasApiData && base == null && squadValue == null) {
            return null;
        }

        String last5 = base == null ? null : base.last5();
        List<TeamRecentMatch> details = base == null ? null : base.recent();
        LocalDate lastMatchDate = base == null ? null : base.lastMatchDate();
        String lastMatchCompetition = base == null ? null : base.lastMatchCompetition();
        if (!upToMatch.isEmpty()) {
            List<TeamRecentMatch> recent5 = upToMatch.stream().limit(5).toList();
            last5 = String.join("", recent5.stream().map(TeamRecentMatch::result).toList());
            // Rakip ya da skor eksikse istem harf dizisini yazar.
            details = recent5.stream().allMatch(m -> m.opponent() != null && m.goalsFor() != null) ? recent5 : null;
            TeamRecentMatch previous = upToMatch.stream().filter(m -> m.kickoff().isBefore(kickoff.minus(SAME_MATCH))).findFirst().orElse(null);
            if (previous != null) {
                lastMatchDate = previous.kickoff().atZoneSameInstant(ISTANBUL).toLocalDate();
                lastMatchCompetition = previous.competition();
            }
        }

        Integer leaguePosition = null;
        Integer venueMatches = null;
        Double venueGoalsFor = null;
        Double venueGoalsAgainst = null;
        Integer points = null;
        Integer played = null;
        Integer pointsToLeader = null;
        Integer relegationMargin = null;
        String zone = null;
        if (row != null) {
            VenueRecord venue = isHome ? row.home() : row.away();
            leaguePosition = row.rank();
            if (venue != null) {
                venueMatches = venue.played();
                venueGoalsFor = average(venue.goalsFor(), venue.played());
                venueGoalsAgainst = average(venue.goalsAgainst(), venue.played());
            }

            points = row.points();
            played = row.played();
            pointsToLeader = standings.rows().stream().mapToInt(StandingRow::points).max().orElse(row.points()) - row.points();
            relegationMargin = relegationMargin(standings.rows(), row);
            zone = row.description() == null || row.description().isBlank() ? null : row.description().strip();
        } else if (base != null) {
            leaguePosition = base.leaguePosition();
            venueMatches = base.venueMatches();
            venueGoalsFor = base.venueGoalsFor();
            venueGoalsAgainst = base.venueGoalsAgainst();
        }

        // V1'de sonraki maç ve ilk maç yalnızca API verisi ya da araştırmayla oluşan satıra eklenir (kadro değeri tek başına satır açar ama bunları taşımaz).
        boolean hasForm = hasApiData || base != null;
        TeamNextMatch nextMatch = hasForm ? nextMatch(next, match) : null;
        TeamRecentMatch previousMeeting = hasForm ? firstLeg : null;
        Long value = squadValue != null ? squadValue : base == null ? null : base.squadValueEur();

        TeamForm form = new TeamForm(team, last5, leaguePosition, venueMatches, venueGoalsFor, venueGoalsAgainst, lastMatchDate, lastMatchCompetition,
            value, details, previousMeeting, points, played, pointsToLeader, relegationMargin, zone, nextMatch);

        return withStreaks(form, isHome, recent, kickoff);
    }

    /**
     * Maç öncesi saha formu ve seriler; bitmiş maç açılsa da maçın kendisi sayılmaz (v1'deki ApplyStreaks).
     *
     * @param form Form satırı
     * @param isHome Takım bu maçta ev sahibi mi (saha formu iç saha maçlarından)
     * @param recent Takımın oynanmış maçları
     * @param kickoff Bu maçın başlama zamanı
     * @return Saha formu ve serileri doldurulmuş satır; bu maçtan önce maç yoksa satırın kendisi
     */
    static TeamForm withStreaks(TeamForm form, boolean isHome, List<TeamRecentMatch> recent, OffsetDateTime kickoff) {
        List<TeamRecentMatch> before = recent.stream()
            .filter(m -> m.kickoff().isBefore(kickoff.minus(SAME_MATCH)))
            .sorted(Comparator.comparing(TeamRecentMatch::kickoff).reversed())
            .toList();
        if (before.isEmpty()) {
            return form;
        }

        String venue = String.join("", before.stream()
            .filter(m -> Boolean.valueOf(isHome).equals(m.isHome()) && Boolean.TRUE.equals(m.isLeague()))
            .limit(VENUE_FORM_MATCHES)
            .map(TeamRecentMatch::result)
            .toList());
        FormStreaks streaks = new FormStreaks(
            streak(before, m -> "W".equals(m.result())),
            streak(before, m -> !"L".equals(m.result())),
            streak(before, m -> m.goalsFor() != null && m.goalsFor() > 0),
            streak(before, m -> m.goalsAgainst() != null && m.goalsAgainst() == 0),
            streak(before, m -> !"W".equals(m.result())),
            streak(before, m -> m.goalsAgainst() != null && m.goalsAgainst() > 0));

        return form.withStreaks(venue.isEmpty() ? null : venue, streaks);
    }

    private static int streak(List<TeamRecentMatch> before, Predicate<TeamRecentMatch> holds) {
        return (int) before.stream().limit(STREAK_MATCHES).takeWhile(holds).count();
    }

    // Araştırmanın satırı fikstürdeki adla birebir eşleşir (v1 araştırması takım adını fikstürden birebir yazdırır).
    private static TeamForm researchedRow(List<TeamForm> researched, String team) {
        if (researched == null) {
            return null;
        }

        return researched.stream().filter(f -> f != null && team.equals(f.team())).findFirst().orElse(null);
    }

    private static StandingRow row(LeagueStandings standings, String team, Integer teamId) {
        if (standings == null) {
            return null;
        }

        return standings.rows().stream()
            .filter(r -> teamId != null && teamId.equals(r.teamId()))
            .findFirst()
            .or(() -> standings.rows().stream().filter(r -> r.team() != null && r.team().equalsIgnoreCase(team)).findFirst())
            .orElse(null);
    }

    // Maç başına ortalama (2 ondalık); o sahada henüz maçı yoksa null.
    private static Double average(int goals, int played) {
        if (played <= 0) {
            return null;
        }

        return new BigDecimal((double) goals / played).setScale(2, RoundingMode.HALF_EVEN).doubleValue();
    }

    /**
     * Küme düşme bölgesine göre puan farkı: takım bölgenin üstündeyse bölgedeki ilk takımdan farkı (≥ 0), bölgedeyse güvenli son sıradaki takımdan farkı (≤ 0).
     *
     * @param rows Tablo satırları
     * @param row Takımın satırı
     * @return Puan farkı; tabloda küme düşme bölgesi yoksa null
     */
    static Integer relegationMargin(List<StandingRow> rows, StandingRow row) {
        List<StandingRow> ordered = rows.stream().sorted(Comparator.comparingInt(StandingRow::rank)).toList();
        int first = -1;
        for (int i = 0; i < ordered.size(); i++) {
            String description = ordered.get(i).description();
            if (description != null && description.toLowerCase(Locale.ROOT).contains("relegation")) {
                first = i;
                break;
            }
        }

        if (first <= 0) {
            return null;
        }

        return row.rank() < ordered.get(first).rank()
            ? row.points() - ordered.get(first).points()
            : row.points() - ordered.get(first - 1).points();
    }

    /**
     * Takımın bu maçtan sonraki ilk resmi maçı (aynı maç ve öncesi sayılmaz).
     *
     * @param next Sonraki maçlar
     * @param match Bu maç
     * @return Sonraki maç; yoksa null
     */
    static TeamNextMatch nextMatch(List<TeamNextMatch> next, MatchSummary match) {
        return next.stream()
            .filter(m -> m.fixtureId() != match.id() && m.kickoff().isAfter(match.kickoff().plus(SAME_MATCH)))
            .min(Comparator.comparing(TeamNextMatch::kickoff))
            .orElse(null);
    }

    /**
     * Eleme turunda iki takımın aynı turnuvadaki önceki karşılaşması (iki ayaklı eşleşmenin ilk maçı), ev sahibinin gözünden.
     *
     * @param match Bu maç
     * @param homeRecent Ev sahibinin oynanmış maçları
     * @return İlk maç; lig / grup maçıysa ya da bulunamazsa null
     */
    public static TeamRecentMatch firstLeg(MatchSummary match, List<TeamRecentMatch> homeRecent) {
        if (!isKnockout(match.round())) {
            return null;
        }

        return homeRecent.stream()
            .filter(m -> m.kickoff().isBefore(match.kickoff().minus(SAME_MATCH)) && m.kickoff().isAfter(match.kickoff().minus(FIRST_LEG_WINDOW))
                && m.opponent() != null && m.opponent().equalsIgnoreCase(match.awayTeam())
                && m.competition() != null && m.competition().equalsIgnoreCase(match.league()))
            .max(Comparator.comparing(TeamRecentMatch::kickoff))
            .orElse(null);
    }

    /**
     * Tur adı eleme turu mu ("Round of 16", "Quarter-finals", "Play-offs"…) ?
     * Lig ("Regular Season"), grup ve lig aşaması ("League Stage") eleme sayılmaz.
     *
     * @param round API-Football league.round
     * @return Eleme turuysa true; tur bilinmiyorsa false
     */
    static boolean isKnockout(String round) {
        if (round == null || round.isEmpty()) {
            return false;
        }

        String lower = round.toLowerCase(Locale.ROOT);

        return !lower.contains("regular season") && !lower.contains("league stage") && !lower.contains("group");
    }
}
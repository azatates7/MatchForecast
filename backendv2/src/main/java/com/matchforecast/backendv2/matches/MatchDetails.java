package com.matchforecast.backendv2.matches;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Objects;
import java.util.Set;
import java.util.stream.Collectors;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.matchforecast.backendv2.matches.MatchData.LeagueStandings;
import com.matchforecast.backendv2.matches.MatchData.LineupPlayer;
import com.matchforecast.backendv2.matches.MatchData.StandingRow;
import com.matchforecast.backendv2.matches.MatchData.TeamLineup;
import com.matchforecast.backendv2.matches.MatchDataParsers.NamedRef;

/**
 * Maç detay ekranının canlı verileri: olaylar (fixtures/events), takım istatistikleri (fixtures/statistics) ve canlı puan durumu; v1'deki ApiFootballOddsProvider ile aynı kurallar ve aynı JSON alanları.
 */
public final class MatchDetails {

    private MatchDetails() {
    }

    // ---------- Yanıt modelleri (v1 ile aynı alanlar) ----------

    /**
     * Olay türleri; v1'deki MatchEventTypes.
     */
    public static final class EventTypes {

        public static final String GOAL = "Goal";
        public static final String OWN_GOAL = "OwnGoal";
        public static final String PENALTY_GOAL = "PenaltyGoal";
        public static final String MISSED_PENALTY = "MissedPenalty";
        public static final String YELLOW_CARD = "YellowCard";
        public static final String RED_CARD = "RedCard";
        public static final String SECOND_YELLOW = "SecondYellow";
        public static final String SUBSTITUTION = "Substitution";
        public static final String VAR = "Var";

        private EventTypes() {
        }
    }

    /**
     * Maç olayı; v1'deki MatchEvent.
     *
     * @param minute Dakika
     * @param extra Uzatma dakikası
     * @param side "home" / "away"
     * @param type EventTypes
     * @param player Golü atan, kartı gören, VAR kararının oyuncusu; değişiklikte giren
     * @param playerId Oyuncu numarası
     * @param related Asist yapan; değişiklikte çıkan
     * @param relatedId İlgili oyuncunun numarası
     * @param detail Kartın gerekçesi ya da VAR kararı
     * @param score Gol olaylarında o golden sonraki skor ("ev-dep")
     */
    public record MatchEvent(int minute, Integer extra, String side, String type, String player, Integer playerId, String related,
                             Integer relatedId, String detail, String score) {

        MatchEvent withScore(String newScore) {
            return new MatchEvent(minute, extra, side, type, player, playerId, related, relatedId, detail, newScore);
        }
    }

    /**
     * Takımın maç istatistikleri; v1'deki TeamMatchStats.
     *
     * @param shots Toplam şut
     * @param shotsOnTarget İsabetli şut
     * @param possession Topa sahip olma (%)
     * @param corners Korner
     * @param yellowCards Sarı kart
     * @param redCards Kırmızı kart
     * @param fouls Faul
     * @param expectedGoals xG
     */
    public record TeamMatchStats(Integer shots, Integer shotsOnTarget, Integer possession, Integer corners, Integer yellowCards, Integer redCards,
                                 Integer fouls, Double expectedGoals) {
    }

    /**
     * @param home Ev sahibi
     * @param away Deplasman
     */
    public record MatchStatistics(TeamMatchStats home, TeamMatchStats away) {
    }

    // ---------- API-Football cevapları ----------

    /**
     * @param errors Hata alanı
     * @param response Olaylar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record EventsResponse(Object errors, List<EventItem> response) implements ApiFootballModels.ApiFootballResponse {
    }

    /**
     * @param time Dakika
     * @param team Takım
     * @param player Oyuncu
     * @param assist Asist / değişiklikteki diğer oyuncu
     * @param type goal / card / subst / var
     * @param detail Ayrıntı
     * @param comments Açıklama
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record EventItem(EventTime time, NamedRef team, NamedRef player, NamedRef assist, String type, String detail, String comments) {
    }

    /**
     * @param elapsed Dakika
     * @param extra Uzatma
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record EventTime(Integer elapsed, Integer extra) {
    }

    /**
     * @param errors Hata alanı
     * @param response Takım başına istatistikler
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record StatisticsResponse(Object errors, List<StatisticsItem> response) implements ApiFootballModels.ApiFootballResponse {
    }

    /**
     * @param team Takım
     * @param statistics Değerler
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record StatisticsItem(NamedRef team, List<StatisticEntry> statistics) {
    }

    /**
     * @param type Ad ("Total Shots")
     * @param value Sayı ya da "55%" / "1.21" metni; yoksa null
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record StatisticEntry(String type, Object value) {
    }

    // ---------- Olaylar ----------

    private record RawEvent(int index, int elapsed, Integer extra, String side, String type, String detail, String comments, NamedRef player,
                            NamedRef assist) {
    }

    /**
     * Olayların içinde oyuncu değişikliği var mı (yoksa kadro hiç istenmez).
     *
     * @param response Cevap
     * @return Değişiklik varsa true
     */
    public static boolean hasSubstitution(EventsResponse response) {
        return response != null && response.response() != null
            && response.response().stream().anyMatch(item -> item != null && "subst".equalsIgnoreCase(item.type()));
    }

    /**
     * fixtures/events => olaylar (zaman sırasıyla; penaltı atışları ve tanınmayan türler atlanır); v1'deki ParseEvents.
     * - Taraf: olayın takımı (numara, yoksa ad) ev / deplasmanla eşlenir; eşleşmeyen olay atlanır.
     * - Oyuncu değişikliği: API'nin player / assist alanlarından hangisinin çıkan olduğu sahadaki oyunculardan bulunur (resmi 11 ile başlar, her değişiklikte güncellenir). Kadro yoksa ya da ikisi de belirsizse player = çıkan.
     * - Skor: her golden sonra ev-dep; kendi kalesine golün yönü maçın güncel skoruyla tutan yoruma göre seçilir.
     *
     * @param response Cevap
     * @param match Maç
     * @param lineups Resmi 11'ler (boş olabilir)
     * @return Olaylar
     */
    public static List<MatchEvent> events(EventsResponse response, MatchSummary match, List<TeamLineup> lineups) {
        if (response == null || response.response() == null) {
            return List.of();
        }

        Map<String, Set<Integer>> onPitch = new HashMap<>();
        onPitch.put("home", playerIds(lineups, match.homeTeam()));
        onPitch.put("away", playerIds(lineups, match.awayTeam()));

        List<RawEvent> raw = new ArrayList<>();
        for (int i = 0; i < response.response().size(); i++) {
            EventItem item = response.response().get(i);
            if (item == null || item.time() == null || item.time().elapsed() == null) {
                continue;
            }

            String side = side(item.team(), match);
            String comments = item.comments();
            if (side == null || (comments != null && comments.toLowerCase(Locale.ROOT).contains("shootout"))) {
                continue;
            }

            raw.add(new RawEvent(i, item.time().elapsed(), item.time().extra(), side, item.type() == null ? "" : item.type(),
                item.detail() == null ? "" : item.detail(), comments, item.player(), item.assist()));
        }

        raw.sort(Comparator.comparingInt(RawEvent::elapsed)
            .thenComparingInt(event -> event.extra() == null ? 0 : event.extra())
            .thenComparingInt(RawEvent::index));

        List<MatchEvent> events = new ArrayList<>();
        for (RawEvent event : raw) {
            String detail = event.detail().toLowerCase(Locale.ROOT);
            switch (event.type().toLowerCase(Locale.ROOT)) {
                case "goal" -> {
                    String goalType;
                    if (detail.contains("missed")) {
                        goalType = EventTypes.MISSED_PENALTY;
                    } else if (detail.contains("own")) {
                        goalType = EventTypes.OWN_GOAL;
                    } else if (detail.contains("penalty")) {
                        goalType = EventTypes.PENALTY_GOAL;
                    } else {
                        goalType = EventTypes.GOAL;
                    }

                    NamedRef assist = EventTypes.GOAL.equals(goalType) ? event.assist() : null;
                    events.add(new MatchEvent(event.elapsed(), event.extra(), event.side(), goalType, name(event.player()), id(event.player()),
                        name(assist), id(assist), null, null));
                }
                case "card" -> {
                    String cardType;
                    if (detail.contains("second")) {
                        cardType = EventTypes.SECOND_YELLOW;
                    } else if (detail.contains("red")) {
                        cardType = EventTypes.RED_CARD;
                    } else {
                        cardType = EventTypes.YELLOW_CARD;
                    }

                    events.add(new MatchEvent(event.elapsed(), event.extra(), event.side(), cardType, name(event.player()), id(event.player()),
                        null, null, event.comments(), null));
                }
                case "subst" -> {
                    Set<Integer> pitch = onPitch.get(event.side());
                    boolean playerOn = id(event.player()) != null && pitch.contains(id(event.player()));
                    boolean assistOn = id(event.assist()) != null && pitch.contains(id(event.assist()));
                    NamedRef playerIn = assistOn && !playerOn ? event.player() : event.assist();
                    NamedRef playerOut = assistOn && !playerOn ? event.assist() : event.player();
                    if (id(playerOut) != null) {
                        pitch.remove(id(playerOut));
                    }

                    if (id(playerIn) != null) {
                        pitch.add(id(playerIn));
                    }

                    events.add(new MatchEvent(event.elapsed(), event.extra(), event.side(), EventTypes.SUBSTITUTION, name(playerIn), id(playerIn),
                        name(playerOut), id(playerOut), null, null));
                }
                case "var" -> events.add(new MatchEvent(event.elapsed(), event.extra(), event.side(), EventTypes.VAR, name(event.player()),
                    id(event.player()), null, null, event.detail(), null));
                default -> {
                    // Tanınmayan tür atlanır.
                }
            }
        }

        return withScores(events, match);
    }

    /**
     * Gollere o andaki skoru yazar; kendi kalesine golün yönü güncel skorla tutan yoruma göre seçilir (skor bilinmiyorsa rakibe yazılır).
     *
     * @param events Olaylar
     * @param match Maç
     * @return Skorlu olaylar
     */
    static List<MatchEvent> withScores(List<MatchEvent> events, MatchSummary match) {
        int[] finalForOpponent = new int[2];
        List<MatchEvent> forOpponent = applyScores(events, true, finalForOpponent);
        if (match.homeGoals() == null || match.awayGoals() == null
            || (finalForOpponent[0] == match.homeGoals() && finalForOpponent[1] == match.awayGoals())) {
            return forOpponent;
        }

        int[] finalForOwnTeam = new int[2];
        List<MatchEvent> forOwnTeam = applyScores(events, false, finalForOwnTeam);

        return finalForOwnTeam[0] == match.homeGoals() && finalForOwnTeam[1] == match.awayGoals() ? forOwnTeam : forOpponent;
    }

    private static List<MatchEvent> applyScores(List<MatchEvent> events, boolean ownGoalForOpponent, int[] score) {
        int home = 0;
        int away = 0;
        List<MatchEvent> result = new ArrayList<>(events.size());
        for (MatchEvent event : events) {
            boolean goal = EventTypes.GOAL.equals(event.type()) || EventTypes.PENALTY_GOAL.equals(event.type()) || EventTypes.OWN_GOAL.equals(event.type());
            if (!goal) {
                result.add(event);
                continue;
            }

            boolean forHome = "home".equals(event.side()) ^ (EventTypes.OWN_GOAL.equals(event.type()) && ownGoalForOpponent);
            if (forHome) {
                home++;
            } else {
                away++;
            }

            result.add(event.withScore(home + "-" + away));
        }

        score[0] = home;
        score[1] = away;

        return result;
    }

    private static String side(NamedRef team, MatchSummary match) {
        if (team == null) {
            return null;
        }

        // Takım numarası ikisinde de varsa numarayla, yoksa adla.
        if (team.id() != null && match.homeTeamId() != null) {
            if (team.id().equals(match.homeTeamId())) {
                return "home";
            }

            return team.id().equals(match.awayTeamId()) ? "away" : null;
        }

        if (match.homeTeam().equals(team.name())) {
            return "home";
        }

        return match.awayTeam().equals(team.name()) ? "away" : null;
    }

    private static Set<Integer> playerIds(List<TeamLineup> lineups, String team) {
        if (lineups == null) {
            return new HashSet<>();
        }

        return lineups.stream()
            .filter(lineup -> team.equals(lineup.team()))
            .findFirst()
            .map(lineup -> lineup.players().stream().map(LineupPlayer::playerId).filter(Objects::nonNull).collect(Collectors.toCollection(HashSet::new)))
            .orElseGet(HashSet::new);
    }

    private static String name(NamedRef person) {
        if (person == null || person.name() == null || person.name().isBlank()) {
            return null;
        }

        return person.name().trim();
    }

    private static Integer id(NamedRef person) {
        return person == null ? null : person.id();
    }

    // ---------- İstatistikler ----------

    /**
     * fixtures/statistics => iki takımın istatistikleri; v1'deki ParseStatistics.
     * Takım numarası biliniyorsa ona göre, bilinmiyorsa sıraya göre (ilk ev sahibi) eşlenir. İki takımın verisi yoksa null.
     *
     * @param response Cevap
     * @param match Maç
     * @return İstatistikler
     */
    public static MatchStatistics statistics(StatisticsResponse response, MatchSummary match) {
        if (response == null || response.response() == null || response.response().size() < 2) {
            return null;
        }

        List<StatisticsItem> teams = response.response();
        StatisticsItem home = match.homeTeamId() == null ? null : teams.stream().filter(team -> teamId(team) != null && teamId(team).equals(match.homeTeamId()))
            .findFirst().orElse(null);
        StatisticsItem away = match.awayTeamId() == null ? null : teams.stream().filter(team -> teamId(team) != null && teamId(team).equals(match.awayTeamId()))
            .findFirst().orElse(null);
        if (home == null || away == null) {
            home = teams.get(0);
            away = teams.get(1);
        }

        return new MatchStatistics(teamStats(home), teamStats(away));
    }

    /**
     * Bitmiş bir maçın iki takımının xG değeri; v1'deki MatchXg.
     *
     * @param homeTeamId Ev sahibi numarası
     * @param homeXg Ev sahibinin xG'si; sağlayıcı vermediyse null
     * @param awayTeamId Deplasman numarası
     * @param awayXg Deplasmanın xG'si; sağlayıcı vermediyse null
     */
    public record MatchXg(int homeTeamId, Double homeXg, int awayTeamId, Double awayXg) {
    }

    /**
     * fixtures/statistics => iki takımın xG'si; ilk takım ev sahibi sayılır (API sırası).
     *
     * @param response Cevap
     * @return XG'ler; iki takımın numarası okunamazsa null
     */
    static MatchXg matchXg(StatisticsResponse response) {
        if (response == null || response.response() == null || response.response().size() < 2) {
            return null;
        }

        StatisticsItem home = response.response().get(0);
        StatisticsItem away = response.response().get(1);
        if (teamId(home) == null || teamId(away) == null) {
            return null;
        }

        return new MatchXg(teamId(home), teamStats(home).expectedGoals(), teamId(away), teamStats(away).expectedGoals());
    }

    private static Integer teamId(StatisticsItem item) {
        return item == null || item.team() == null ? null : item.team().id();
    }

    private static TeamMatchStats teamStats(StatisticsItem team) {
        Map<String, Double> values = new LinkedHashMap<>();
        if (team != null && team.statistics() != null) {
            for (StatisticEntry entry : team.statistics()) {
                if (entry != null && entry.type() != null) {
                    values.put(entry.type().toLowerCase(Locale.ROOT), number(entry.value()));
                }
            }
        }

        return new TeamMatchStats(rounded(values, "total shots"), rounded(values, "shots on goal"), rounded(values, "ball possession"),
            rounded(values, "corner kicks"), rounded(values, "yellow cards"), rounded(values, "red cards"), rounded(values, "fouls"),
            values.get("expected_goals"));
    }

    private static Integer rounded(Map<String, Double> values, String name) {
        Double value = values.get(name);

        // C# Math.Round varsayılanı gibi yarımlar çifte yuvarlanır.
        return value == null ? null : (int) Math.rint(value);
    }

    /**
     * @param value Sayı ya da "55%" / "1.21" metni
     * @return Sayı; okunamazsa null
     */
    static Double number(Object value) {
        if (value instanceof Number number) {
            return number.doubleValue();
        } else if (value instanceof String text) {
            String trimmed = text.trim();
            while (trimmed.endsWith("%")) {
                trimmed = trimmed.substring(0, trimmed.length() - 1);
            }

            try {
                return Double.parseDouble(trimmed.trim());
            } catch (NumberFormatException ex) {
                return null;
            }
        }

        return null;
    }

    // ---------- Canlı puan durumu ----------

    /**
     * Ligin oynanmakta olan maçlarının anlık skoru tabloya işlenir; v1'deki ApplyLive.
     * Her takıma bir maç, attığı / yediği gol ve skora göre G/B/M ile puan eklenir; tablo puan, averaj, atılan gol ve eski sıraya göre yeniden dizilir. Bölge açıklaması sıraya aittir.
     * Skoru bilinmeyen ya da takımı tabloda olmayan maç atlanır; işlenecek maç yoksa tablo olduğu gibi döner.
     *
     * @param standings Puan durumu
     * @param leagueMatches Ligin maçları
     * @return Canlı puan durumu
     */
    public static LeagueStandings applyLive(LeagueStandings standings, List<MatchSummary> leagueMatches) {
        List<StandingRow> rows = new ArrayList<>(standings.rows());
        Set<Integer> seen = new HashSet<>();
        boolean applied = false;
        for (MatchSummary match : leagueMatches) {
            if (!MatchStatus.isLive(match.status()) || !seen.add(match.id()) || match.homeGoals() == null || match.awayGoals() == null) {
                continue;
            }

            int home = indexOf(rows, match.homeTeamId(), match.homeTeam());
            int away = indexOf(rows, match.awayTeamId(), match.awayTeam());
            if (home < 0 || away < 0 || home == away) {
                continue;
            }

            rows.set(home, withResult(rows.get(home), match.homeGoals(), match.awayGoals(), match.awayTeam(), match.elapsed()));
            rows.set(away, withResult(rows.get(away), match.awayGoals(), match.homeGoals(), match.homeTeam(), match.elapsed()));
            applied = true;
        }

        if (!applied) {
            return standings;
        }

        Map<Integer, String> zones = new HashMap<>();
        for (StandingRow row : standings.rows()) {
            zones.putIfAbsent(row.rank(), row.description());
        }

        rows.sort(Comparator.comparingInt(StandingRow::points).reversed()
            .thenComparing(Comparator.comparingInt(StandingRow::goalsDiff).reversed())
            .thenComparing(Comparator.comparingInt(StandingRow::goalsFor).reversed())
            .thenComparingInt(StandingRow::rank));
        List<StandingRow> ordered = new ArrayList<>();
        for (int i = 0; i < rows.size(); i++) {
            StandingRow r = rows.get(i);
            int rank = i + 1;
            ordered.add(new StandingRow(rank, r.teamId(), r.team(), r.logo(), r.played(), r.win(), r.draw(), r.lose(), r.goalsFor(), r.goalsAgainst(),
                r.goalsDiff(), r.points(), r.form(), zones.get(rank), r.liveScore(), r.liveVs(), r.liveMinute(), r.rank() - rank, r.home(), r.away()));
        }

        return new LeagueStandings(standings.league(), standings.group(), ordered, true);
    }

    private static int indexOf(List<StandingRow> rows, Integer teamId, String team) {
        for (int i = 0; i < rows.size(); i++) {
            StandingRow row = rows.get(i);
            if ((row.teamId() != null && row.teamId().equals(teamId)) || row.team().equals(team)) {
                return i;
            }
        }

        return -1;
    }

    private static StandingRow withResult(StandingRow r, int scored, int conceded, String opponent, Integer minute) {
        int win = scored > conceded ? 1 : 0;
        int draw = scored == conceded ? 1 : 0;
        int lose = scored < conceded ? 1 : 0;

        return new StandingRow(r.rank(), r.teamId(), r.team(), r.logo(), r.played() + 1, r.win() + win, r.draw() + draw, r.lose() + lose,
            r.goalsFor() + scored, r.goalsAgainst() + conceded, r.goalsDiff() + scored - conceded, r.points() + win * 3 + draw, r.form(),
            r.description(), scored + "-" + conceded, opponent, minute, r.rankChange(), r.home(), r.away());
    }
}
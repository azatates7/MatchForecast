package com.matchforecast.backendv2.matches;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.OffsetDateTime;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Objects;
import java.util.Set;
import java.util.regex.Pattern;
import java.util.stream.Collectors;

import com.matchforecast.backendv2.matches.ApiFootballModels.FixtureItem;
import com.matchforecast.backendv2.matches.ApiFootballModels.FixturesResponse;
import com.matchforecast.backendv2.matches.ApiFootballModels.Team;
import com.matchforecast.backendv2.models.common.match.Bet365Odds;
import com.matchforecast.backendv2.models.common.match.CachedStandings;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MarketOdds;
import com.matchforecast.backendv2.models.common.match.MarketPrice;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.StandingGroup;
import com.matchforecast.backendv2.models.common.match.StandingRow;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.models.common.match.VenueRecord;
import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.fasterxml.jackson.annotation.JsonProperty;

/**
 * API-Football cevaplarından tahmin girdileri; v1'deki ParseRecentMatches, ParseNextMatches, ParseLineups, ParseStandingGroups / PickGroup ve MarketOddsParser ile aynı kurallar.
 */
public final class MatchDataParsers {

    private static final int BET365_ID = 8;
    private static final Set<String> NOT_PLAYED = Set.of("PST", "CANC", "ABD", "AWD", "WO");
    private static final Set<String> FINISHED = Set.of("FT", "AET", "PEN");

    private static final Pattern LEAGUE_WEEK = Pattern.compile(".+ - \\s*\\d+\\s*");

    private MatchDataParsers() {
    }

    /**
     * Takımın son maçları: yalnızca bitmiş (FT / AET / PEN) resmi maçlar, en yeni önce.
     * Sonuç önce teams.{taraf}.winner'dan (uzatma ve penaltıda kazananı da verir), yoksa gollerden; hazırlık maçları ("Friendlies") atılır.
     *
     * @param response Fikstür cevabı
     * @param teamId Takım numarası
     * @return Maçlar
     */
    public static List<TeamRecentMatch> recentMatches(FixturesResponse response, int teamId) {
        List<TeamRecentMatch> result = new ArrayList<>();
        for (FixtureItem item : items(response)) {
            if (item.fixture() == null || item.teams() == null || item.goals() == null || !FINISHED.contains(status(item))) {
                continue;
            }

            String league = league(item);
            OffsetDateTime kickoff = kickoff(item);
            Side side = side(item, teamId);
            if (league.toLowerCase(Locale.ROOT).contains("friendlies") || kickoff == null || side == null) {
                continue;
            }

            Integer own = side.home() ? item.goals().home() : item.goals().away();
            Integer opponentGoals = side.home() ? item.goals().away() : item.goals().home();
            String res;
            if (Boolean.TRUE.equals(side.team().winner())) {
                res = "W";
            } else if (Boolean.FALSE.equals(side.team().winner())) {
                res = "L";
            } else if (own != null && opponentGoals != null) {
                res = own > opponentGoals ? "W" : own < opponentGoals ? "L" : "D";
            } else {
                continue;
            }

            String city = item.fixture().venue() == null ? null : ApiFootballModels.city(item.fixture().venue().city());
            result.add(new TeamRecentMatch(kickoff, league, res, item.fixture().id(), side.opponent().name(), side.home(), own, opponentGoals, city, null,
                isLeagueRound(item.league() == null ? null : item.league().round()), item.league() == null ? null : item.league().id(),
                item.league() == null ? null : item.league().season(), item.fixture().venue() == null ? null : item.fixture().venue().name()));
        }

        result.sort(Comparator.comparing(TeamRecentMatch::kickoff).reversed());

        return result;
    }

    /**
     * Tur adı ulusal lig haftası mı ("Regular Season - 15", "Apertura - 5", "Championship Round - 3") ?
     * Kupa turları, grup maçları, Avrupa lig aşaması ("League Stage - 6") ve Uluslar Ligi ("League A - 3") lig sayılmaz.
     *
     * @param round API-Football league.round
     * @return Lig haftasıysa true, değilse false; tur bilinmiyorsa null
     */
    public static Boolean isLeagueRound(String round) {
        if (round == null || round.isBlank()) {
            return null;
        }

        String lower = round.toLowerCase(Locale.ROOT);

        return LEAGUE_WEEK.matcher(round).matches() && !lower.startsWith("league ") && !lower.contains("group") && !lower.contains("qualif");
    }

    /**
     * Takımın sonraki maçları, en yakın önce; hazırlık maçları ve ertelenmiş / iptal / hükmen maçlar atılır.
     *
     * @param response Fikstür cevabı
     * @param teamId Takım numarası
     * @return Maçlar
     */
    public static List<TeamNextMatch> nextMatches(FixturesResponse response, int teamId) {
        List<TeamNextMatch> result = new ArrayList<>();
        for (FixtureItem item : items(response)) {
            if (item.fixture() == null || item.teams() == null || NOT_PLAYED.contains(status(item))) {
                continue;
            }

            String league = league(item);
            OffsetDateTime kickoff = kickoff(item);
            Side side = side(item, teamId);
            if (league.toLowerCase(Locale.ROOT).contains("friendlies") || kickoff == null || side == null) {
                continue;
            }

            result.add(new TeamNextMatch(kickoff, league, item.fixture().id(), side.opponent().name(), side.home()));
        }

        result.sort(Comparator.comparing(TeamNextMatch::kickoff));

        return result;
    }

    /**
     * Resmi ilk 11'ler ve yedekler; 11 oyuncusu olmayan (eksik / bozuk) kadro atlanır.
     *
     * @param response İlk 11 cevabı
     * @return Kadrolar
     */
    public static List<TeamLineup> lineups(LineupsResponse response) {
        List<TeamLineup> result = new ArrayList<>();
        for (LineupItem item : response.response() == null ? List.<LineupItem>of() : response.response()) {
            String team = item.team() == null ? null : item.team().name();
            if (team == null || team.isBlank() || item.startXI() == null) {
                continue;
            }

            List<LineupPlayer> players = lineupPlayers(item.startXI());
            if (players.size() != 11) {
                continue;
            }

            List<LineupPlayer> substitutes = item.substitutes() == null ? List.of() : lineupPlayers(item.substitutes());
            String coach = item.coach() == null || item.coach().name() == null ? null : item.coach().name().trim();
            result.add(new TeamLineup(team.trim(), item.formation() == null ? null : item.formation().trim(), players, TeamLineup.OFFICIAL,
                coach == null || coach.isEmpty() ? null : coach, substitutes.isEmpty() ? null : substitutes));
        }

        return result;
    }

    // StartXI / substitutes dizisi; adı olmayan oyuncu atlanır.
    private static List<LineupPlayer> lineupPlayers(List<XiEntry> entries) {
        return entries.stream()
            .filter(Objects::nonNull)
            .map(XiEntry::player)
            .filter(Objects::nonNull)
            .filter(player -> player.name() != null && !player.name().isEmpty())
            .map(player -> new LineupPlayer(player.name().trim(), player.number(), position(player.pos()), player.id(),
                player.id() == null ? null : "https://media.api-sports.io/football/players/" + player.id() + ".png"))
            .toList();
    }

    /**
     * Ligin tüm grupları; her iç dizi bir gruptur, satırlar sıraya göre.
     *
     * @param response Puan durumu cevabı
     * @return Gruplar
     */
    public static CachedStandings standingGroups(StandingsResponse response) {
        if (response.response() == null || response.response().isEmpty() || response.response().get(0).league() == null) {
            return new CachedStandings("", List.of());
        }

        StandingsLeague league = response.response().get(0).league();
        List<StandingGroup> groups = new ArrayList<>();
        for (List<StandingEntry> group : league.standings() == null ? List.<List<StandingEntry>>of() : league.standings()) {
            if (group == null) {
                continue;
            }

            List<StandingRow> rows = group.stream().map(MatchDataParsers::standingRow).filter(Objects::nonNull)
                .sorted(Comparator.comparingInt(StandingRow::rank)).toList();
            if (!rows.isEmpty()) {
                String name = group.stream().map(StandingEntry::group).filter(Objects::nonNull).findFirst().orElse(null);
                groups.add(new StandingGroup(name, rows));
            }
        }

        return new CachedStandings(league.name() == null ? "" : league.name(), groups);
    }

    /**
     * Maçın takımlarını (numara, yoksa ad) içeren grubu seçer; yoksa ilk grubu alır. Grup adı lig adını tekrarlıyorsa gösterilmez.
     *
     * @param standings Ligin grupları
     * @param match Maç
     * @return Puan durumu; grup yoksa ya da 2 takımdan azsa null
     */
    public static LeagueStandings pickGroup(CachedStandings standings, MatchSummary match) {
        StandingGroup group = standings.groups().stream()
            .filter(g -> g.rows().stream().anyMatch(row -> (row.teamId() != null
                && (row.teamId().equals(match.homeTeamId()) || row.teamId().equals(match.awayTeamId())))
                || row.team().equals(match.homeTeam()) || row.team().equals(match.awayTeam())))
            .findFirst()
            .orElse(standings.groups().isEmpty() ? null : standings.groups().get(0));
        if (group == null || group.rows().size() < 2) {
            return null;
        }

        String name = group.name() != null && !repeatsLeague(group.name(), standings.league()) ? group.name() : null;

        return new LeagueStandings(standings.league(), name, group.rows(), false);
    }

    /**
     * Grup adının tüm kelimeleri lig adında geçiyorsa grup adı ligi tekrarlıyor sayılır ("UEFA Conference League" => gizlenir, "Group A" => gösterilir).
     *
     * @param group Grup adı
     * @param league Lig adı
     * @return Tekrarlıyorsa true
     */
    static boolean repeatsLeague(String group, String league) {
        Set<String> words = words(group);

        return !words.isEmpty() && words(league).containsAll(words);
    }

    /**
     * Bahis şirketlerinin oranlarından marjı çıkarılmış ortalama olasılık ve ortalama oran.
     * Her şirket için oranlar 1 / oran ile olasılığa çevrilir ve seçeneklerin toplamı 1 olacak şekilde ölçeklenir; sonra şirketler ortalanır.
     * Bir pazarın seçeneklerinden biri eksik veya 1'den küçük / eşitse o şirketin o pazarı atlanır.
     * Pazarlar: Match Winner (1), Goals Over/Under (5: 2.5), Both Teams Score (8), First Half Winner (13).
     *
     * @param response Oran cevabı
     * @return Oranlar; yoksa EMPTY
     */
    public static MarketOdds marketOdds(OddsResponse response) {
        if (response.response() == null || response.response().isEmpty() || response.response().get(0).bookmakers() == null) {
            return MarketOdds.EMPTY;
        }

        Accumulator result = new Accumulator(3);
        Accumulator over = new Accumulator(2);
        Accumulator btts = new Accumulator(2);
        Accumulator firstHalf = new Accumulator(3);
        Bet365Odds bet365 = null;
        for (Bookmaker bookmaker : response.response().get(0).bookmakers()) {
            if (bookmaker.bets() == null) {
                continue;
            }

            Map<Integer, double[]> own = new HashMap<>();
            for (Bet bet : bookmaker.bets()) {
                if (bet.values() == null || bet.id() == null) {
                    continue;
                }

                double[] odds = switch (bet.id()) {
                    case 1, 13 -> odds(bet.values(), "Home", "Draw", "Away");
                    case 5 -> odds(bet.values(), "Over 2.5", "Under 2.5");
                    case 8 -> odds(bet.values(), "Yes", "No");
                    default -> null;
                };
                if (odds == null) {
                    continue;
                }

                own.put(bet.id(), odds);
                switch (bet.id()) {
                    case 1 -> result.add(odds);
                    case 5 -> over.add(odds);
                    case 8 -> btts.add(odds);
                    default -> firstHalf.add(odds);
                }
            }

            if (Integer.valueOf(BET365_ID).equals(bookmaker.id()) && !own.isEmpty()) {
                bet365 = new Bet365Odds(at(own, 1, 0), at(own, 1, 1), at(own, 1, 2), at(own, 5, 0), at(own, 5, 1), at(own, 8, 0), at(own, 8, 1),
                    at(own, 13, 0), at(own, 13, 1), at(own, 13, 2), response.response().get(0).update());
            }
        }

        return new MarketOdds(result.count, result.price(0), result.price(1), result.price(2), over.price(0), btts.price(0),
            firstHalf.price(0), firstHalf.price(1), firstHalf.price(2), bet365);
    }

    private static Double at(Map<Integer, double[]> odds, int bet, int index) {
        double[] values = odds.get(bet);

        return values == null ? null : values[index];
    }

    /**
     * İstenen seçeneklerin oranları, verilen sırayla; biri eksik veya 1'den küçük / eşitse null.
     *
     * @param values Seçenekler
     * @param names Seçenek adları
     * @return Oranlar
     */
    private static double[] odds(List<BetValue> values, String... names) {
        double[] odds = new double[names.length];
        for (int i = 0; i < names.length; i++) {
            String name = names[i];
            BetValue match = values.stream().filter(v -> v.value() != null && name.equalsIgnoreCase(String.valueOf(v.value()))).findFirst().orElse(null);
            if (match == null || match.odd() == null) {
                return null;
            }

            double odd;
            try {
                odd = Double.parseDouble(String.valueOf(match.odd()).trim());
            } catch (NumberFormatException ex) {
                return null;
            }

            if (odd <= 1) {
                return null;
            }

            odds[i] = odd;
        }

        return odds;
    }

    /**
     * @param entry Puan durumu girdisi
     * @return Satır; sıra veya takım adı yoksa null
     */
    private static StandingRow standingRow(StandingEntry entry) {
        if (entry == null || entry.rank() == null || entry.team() == null || entry.team().name() == null) {
            return null;
        }

        TeamRecord all = entry.all();
        GoalsForAgainst goals = all == null ? null : all.goals();

        return new StandingRow(entry.rank(), entry.team().id(), entry.team().name(), entry.team().logo(),
            num(all == null ? null : all.played()), num(all == null ? null : all.win()), num(all == null ? null : all.draw()),
            num(all == null ? null : all.lose()), num(goals == null ? null : goals.goalsFor()), num(goals == null ? null : goals.against()),
            num(entry.goalsDiff()), num(entry.points()), blankToNull(entry.form()), blankToNull(entry.description()),
            null, null, null, null, venue(entry.home()), venue(entry.away()));
    }

    /**
     * @param record İç saha / deplasman bölümü
     * @return Bölüm; oynanan maç sayısı yoksa null
     */
    private static VenueRecord venue(TeamRecord record) {
        if (record == null || record.played() == null) {
            return null;
        }

        GoalsForAgainst goals = record.goals();

        return new VenueRecord(record.played(), num(goals == null ? null : goals.goalsFor()), num(goals == null ? null : goals.against()));
    }

    /**
     * API kısaltması (G / D / M / F) => mevki adı.
     *
     * @param pos Kısaltma
     * @return Mevki; bilinmiyorsa null
     */
    private static String position(String pos) {
        if (pos == null) {
            return null;
        }

        return switch (pos.trim().toUpperCase(Locale.ROOT)) {
            case "G" -> "Goalkeeper";
            case "D" -> "Defender";
            case "M" -> "Midfielder";
            case "F" -> "Attacker";
            default -> null;
        };
    }

    /**
     * @param item Fikstür
     * @param teamId Takım numarası
     * @return Takımın tarafı; maçta yoksa null
     */
    private static Side side(FixtureItem item, int teamId) {
        Team home = item.teams().home();
        Team away = item.teams().away();
        if (home != null && Integer.valueOf(teamId).equals(home.id())) {
            return new Side(true, home, away == null ? new Team(null, null, null) : away);
        } else if (away != null && Integer.valueOf(teamId).equals(away.id())) {
            return new Side(false, away, home == null ? new Team(null, null, null) : home);
        }

        return null;
    }

    /**
     * @param item Fikstür
     * @return Durum kodu; yoksa boş
     */
    private static String status(FixtureItem item) {
        return item.fixture().status() == null || item.fixture().status().code() == null ? "" : item.fixture().status().code();
    }

    /**
     * @param item Fikstür
     * @return Lig adı (kırpılmış); yoksa boş
     */
    private static String league(FixtureItem item) {
        return item.league() == null || item.league().name() == null ? "" : item.league().name().trim();
    }

    /**
     * @param item Fikstür
     * @return Başlama zamanı; okunamıyorsa null
     */
    private static OffsetDateTime kickoff(FixtureItem item) {
        try {
            return item.fixture().date() == null ? null : OffsetDateTime.parse(item.fixture().date());
        } catch (DateTimeParseException ex) {
            return null;
        }
    }

    /**
     * @param response Fikstür cevabı
     * @return Maçlar
     */
    private static List<FixtureItem> items(FixturesResponse response) {
        return response.response() == null ? List.of() : response.response();
    }

    /**
     * @param text Metin
     * @return Küçük harfli kelimeler (boşluk, tire, eğik çizgi ile ayrılmış)
     */
    private static Set<String> words(String text) {
        return Arrays.stream(text.split("[ \\-/]+")).filter(word -> !word.isEmpty()).map(word -> word.toLowerCase(Locale.ROOT))
            .collect(Collectors.toCollection(HashSet::new));
    }

    /**
     * @param value Sayı
     * @return Null ise 0
     */
    private static int num(Integer value) {
        return value == null ? 0 : value;
    }

    /**
     * @param value Metin
     * @return Boşsa null
     */
    private static String blankToNull(String value) {
        return value == null || value.isBlank() ? null : value;
    }

    /**
     * Takımın maçtaki tarafı.
     *
     * @param home Ev sahibi mi
     * @param team Takım
     * @param opponent Rakip
     */
    private record Side(boolean home, Team team, Team opponent) {
    }

    /**
     * Bahis şirketlerinin olasılık ve oran toplamları.
     */
    private static final class Accumulator {

        private final double[] probability;
        private final double[] odd;
        private int count;

        /**
         * @param size Seçenek sayısı
         */
        Accumulator(int size) {
            this.probability = new double[size];
            this.odd = new double[size];
        }

        /**
         * @param odds Bir şirketin oranları; null ise atlanır
         */
        void add(double[] odds) {
            if (odds == null) {
                return;
            }

            double total = 0;
            for (double o : odds) {
                total += 1 / o;
            }

            for (int i = 0; i < odds.length; i++) {
                probability[i] += (1 / odds[i]) / total;
                odd[i] += odds[i];
            }

            count++;
        }

        /**
         * @param index Seçenek
         * @return Ortalama fiyat (oran 2 basamağa yuvarlanır); şirket yoksa null
         */
        MarketPrice price(int index) {
            if (count == 0) {
                return null;
            }

            double averageOdd = BigDecimal.valueOf(odd[index] / count).setScale(2, RoundingMode.HALF_EVEN).doubleValue();

            return new MarketPrice(probability[index] / count, averageOdd);
        }
    }

    // API-Football cevap modelleri (yalnızca kullanılan alanlar).

    /**
     * @param errors Hata alanı
     * @param response Takımların ilk 11'leri
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record LineupsResponse(Object errors, List<LineupItem> response) implements ApiFootballModels.ApiFootballResponse {
    }

    /**
     * @param team Takım
     * @param coach Teknik direktör
     * @param formation Diziliş
     * @param startXI İlk 11
     * @param substitutes Yedekler
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record LineupItem(NamedRef team, NamedRef coach, String formation, @JsonProperty("startXI") List<XiEntry> startXI,
                             List<XiEntry> substitutes) {
    }

    /**
     * @param player Oyuncu
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record XiEntry(XiPlayer player) {
    }

    /**
     * @param id Oyuncu numarası
     * @param name Ad
     * @param number Forma numarası
     * @param pos Mevki kısaltması
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record XiPlayer(Integer id, String name, Integer number, String pos) {
    }

    /**
     * @param id Numara
     * @param name Ad
     * @param logo Logo adresi
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record NamedRef(Integer id, String name, String logo) {
    }

    /**
     * @param errors Hata alanı
     * @param response Lig
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record StandingsResponse(Object errors, List<StandingsItem> response) implements ApiFootballModels.ApiFootballResponse {
    }

    /**
     * @param league Lig
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record StandingsItem(StandingsLeague league) {
    }

    /**
     * @param name Lig adı
     * @param standings Gruplar (her iç dizi bir grup)
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record StandingsLeague(String name, List<List<StandingEntry>> standings) {
    }

    /**
     * @param rank Sıra
     * @param team Takım
     * @param points Puan
     * @param goalsDiff Averaj
     * @param group Grup adı
     * @param form Form
     * @param description Bölge
     * @param all Tüm maçlar
     * @param home İç saha
     * @param away Deplasman
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record StandingEntry(Integer rank, NamedRef team, Integer points, Integer goalsDiff, String group, String form, String description,
                                TeamRecord all, TeamRecord home, TeamRecord away) {
    }

    /**
     * @param played Oynanan
     * @param win Galibiyet
     * @param draw Beraberlik
     * @param lose Mağlubiyet
     * @param goals Goller
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record TeamRecord(Integer played, Integer win, Integer draw, Integer lose, GoalsForAgainst goals) {
    }

    /**
     * @param goalsFor Atılan (JSON'da "for")
     * @param against Yenilen
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record GoalsForAgainst(@JsonProperty("for") Integer goalsFor, Integer against) {
    }

    /**
     * @param errors Hata alanı
     * @param response Maç (tek eleman)
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record OddsResponse(Object errors, List<OddsItem> response) implements ApiFootballModels.ApiFootballResponse {
    }

    /**
     * @param update Oranların güncellenme zamanı
     * @param bookmakers Bahis şirketleri
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record OddsItem(String update, List<Bookmaker> bookmakers) {
    }

    /**
     * @param id Şirket numarası (bet365: 8)
     * @param bets Pazarlar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Bookmaker(Integer id, List<Bet> bets) {
    }

    /**
     * @param id Pazar numarası
     * @param values Seçenekler
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Bet(Integer id, List<BetValue> values) {
    }

    /**
     * @param value Seçenek adı (metin ya da sayı gelebilir)
     * @param odd Oran (metin)
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record BetValue(Object value, Object odd) {
    }
}
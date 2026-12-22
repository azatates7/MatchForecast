package com.matchforecast.backendv2.matches;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.function.Function;
import java.util.function.Predicate;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.matchforecast.backendv2.matches.MatchData.LineupPlayer;
import com.matchforecast.backendv2.matches.MatchData.TeamLineup;
import com.matchforecast.backendv2.matches.MatchDataParsers.NamedRef;
import com.matchforecast.backendv2.matches.MatchDetails.EventTypes;
import com.matchforecast.backendv2.matches.MatchDetails.MatchEvent;

/**
 * Canlı ya da bitmiş maçta oyuncu puanları (fixtures/players); v1'deki ParsePlayerRatings, Ordered, ApplyEvents ve oyuncu adı açma kuralları.
 */
public final class PlayerRatings {

    private PlayerRatings() {
    }

    /**
     * Oyuncunun maç puanı; v1'deki PlayerRating (aynı alanlar).
     *
     * @param playerId Oyuncu numarası
     * @param name Ad
     * @param photo Fotoğraf
     * @param position Goalkeeper / Defender / Midfielder / Attacker
     * @param number Forma numarası
     * @param minutes Oynadığı dakika
     * @param rating Puan (bir ondalık); oynadı ama puanı yoksa null
     * @param substitute Oyuna sonradan girdi mi
     * @param captain Kaptan mı
     * @param goals Gol
     * @param assists Asist
     * @param subbedOff Oyundan çıktığı dakika
     * @param subbedOn Oyuna girdiği dakika
     * @param sentOff Atıldı mı
     */
    public record PlayerRating(Integer playerId, String name, String photo, String position, Integer number, Integer minutes, Double rating,
                               boolean substitute, boolean captain, int goals, int assists, Integer subbedOff, Integer subbedOn, boolean sentOff) {

        PlayerRating withSubstitute(boolean value) {
            return new PlayerRating(playerId, name, photo, position, number, minutes, rating, value, captain, goals, assists, subbedOff, subbedOn, sentOff);
        }

        PlayerRating withName(String value) {
            return new PlayerRating(playerId, value, photo, position, number, minutes, rating, substitute, captain, goals, assists, subbedOff, subbedOn,
                sentOff);
        }

        PlayerRating withMarks(Integer off, Integer on, boolean sent) {
            return new PlayerRating(playerId, name, photo, position, number, minutes, rating, substitute, captain, goals, assists, off, on, sent);
        }
    }

    /**
     * V1'deki MatchPlayerRatings: dizilişler yalnızca ilk 11 resmi kadro sırasıyla dizildiyse verilir.
     *
     * @param home Ev sahibi
     * @param away Deplasman
     * @param homeFormation Ev sahibi dizilişi
     * @param awayFormation Deplasman dizilişi
     */
    public record MatchPlayerRatings(List<PlayerRating> home, List<PlayerRating> away, String homeFormation, String awayFormation) {
    }

    // ---------- API-Football cevapları ----------

    /**
     * @param errors Hata alanı
     * @param response Takım başına oyuncular
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record PlayersResponse(Object errors, List<TeamPlayers> response) implements ApiFootballModels.ApiFootballResponse {
    }

    /**
     * @param team Takım
     * @param players Oyuncular
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record TeamPlayers(NamedRef team, List<PlayerEntry> players) {
    }

    /**
     * @param player Oyuncu
     * @param statistics İstatistikler (ilk eleman bu maçınki)
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record PlayerEntry(Person player, List<PlayerStatistics> statistics) {
    }

    /**
     * @param id Numara
     * @param name Ad ("J. Oblak")
     * @param firstname İlk ad ("Jan")
     * @param photo Fotoğraf
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Person(Integer id, String name, String firstname, String photo) {
    }

    /**
     * @param games Oyun bilgisi
     * @param goals Gol / asist
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record PlayerStatistics(Games games, Goals goals) {
    }

    /**
     * @param minutes Dakika
     * @param number Forma numarası
     * @param position G / D / M / F
     * @param rating Puan ("7.3")
     * @param captain Kaptan
     * @param substitute Yedek
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Games(Integer minutes, Integer number, String position, Object rating, Boolean captain, Boolean substitute) {
    }

    /**
     * @param total Gol
     * @param assists Asist
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Goals(Integer total, Integer assists) {
    }

    /**
     * players?team=&season= cevabı (sayfalı).
     *
     * @param errors Hata alanı
     * @param paging Sayfa bilgisi
     * @param response Oyuncular
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record SquadPlayersResponse(Object errors, Paging paging, List<SquadPlayerEntry> response) implements ApiFootballModels.ApiFootballResponse {
    }

    /**
     * @param current Sayfa
     * @param total Toplam sayfa
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Paging(Integer current, Integer total) {
    }

    /**
     * @param player Oyuncu
     * @param statistics Turnuva ve takım başına sezon istatistiği
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record SquadPlayerEntry(Person player, List<PlayerSeasonStats.Entry> statistics) {
    }

    // ---------- Ayrıştırma ----------

    /**
     * fixtures/players => iki takımın puanları; v1'deki ParsePlayerRatings.
     * Takım eşlemesi numarayla, yoksa sırayla (ilk ev sahibi). Hiç oynamayan oyuncu atlanır; iki takımda da oyuncu yoksa null.
     * Sıra: ilk 11 resmi kadrodaki sırayla (diziliş de verilir), kadro yoksa mevkiye göre; ardından oyuna girenler (en çok oynayan önce).
     *
     * @param response Cevap
     * @param match Maç
     * @param lineups Resmi 11'ler (boş olabilir)
     * @return Puanlar
     */
    public static MatchPlayerRatings parse(PlayersResponse response, MatchSummary match, List<TeamLineup> lineups) {
        if (response == null || response.response() == null || response.response().size() < 2) {
            return null;
        }

        List<TeamPlayers> teams = response.response();
        TeamPlayers home = find(teams, match.homeTeamId());
        TeamPlayers away = find(teams, match.awayTeamId());
        if (home == null || away == null) {
            home = teams.get(0);
            away = teams.get(1);
        }

        Ordered homeOrdered = ordered(teamRatings(home), lineup(lineups, match.homeTeam()));
        Ordered awayOrdered = ordered(teamRatings(away), lineup(lineups, match.awayTeam()));
        if (homeOrdered.players().isEmpty() && awayOrdered.players().isEmpty()) {
            return null;
        }

        return new MatchPlayerRatings(homeOrdered.players(), awayOrdered.players(), homeOrdered.formation(), awayOrdered.formation());
    }

    private record Ordered(List<PlayerRating> players, String formation) {
    }

    /**
     * İlk 11 resmi kadrodan belirlenir (API'nin substitute alanı bazı maçlarda oyuna girenler için de false gelir). Kadro varsa kadrodakiler ilk 11, diğerleri oyuna girenler; kadro yoksa substitute alanına göre, mevki sırasıyla.
     */
    private static Ordered ordered(List<PlayerRating> players, TeamLineup lineup) {
        Map<Integer, Integer> order = new HashMap<>();
        if (lineup != null) {
            for (int i = 0; i < lineup.players().size(); i++) {
                LineupPlayer player = lineup.players().get(i);
                if (player.playerId() != null) {
                    order.putIfAbsent(player.playerId(), i);
                }
            }
        }

        boolean fromLineup = !order.isEmpty() && players.stream().anyMatch(p -> p.playerId() != null && order.containsKey(p.playerId()));
        Predicate<PlayerRating> isStarter = fromLineup
            ? p -> p.playerId() != null && order.containsKey(p.playerId())
            : p -> !p.substitute();

        List<PlayerRating> starters = new ArrayList<>(players.stream().filter(isStarter).map(p -> p.withSubstitute(false)).toList());
        starters.sort(fromLineup ? Comparator.comparingInt(p -> order.get(p.playerId())) : Comparator.comparingInt(p -> positionRank(p.position())));
        List<PlayerRating> subs = new ArrayList<>(players.stream().filter(isStarter.negate()).map(p -> p.withSubstitute(true)).toList());
        subs.sort(Comparator.comparingInt((PlayerRating p) -> p.minutes() == null ? 0 : p.minutes()).reversed()
            .thenComparingInt(p -> positionRank(p.position())));

        List<PlayerRating> result = new ArrayList<>(starters);
        result.addAll(subs);

        return new Ordered(result, fromLineup ? lineup.formation() : null);
    }

    private static List<PlayerRating> teamRatings(TeamPlayers team) {
        List<PlayerRating> list = new ArrayList<>();
        if (team == null || team.players() == null) {
            return list;
        }

        for (PlayerEntry entry : team.players()) {
            if (entry == null || entry.player() == null || entry.statistics() == null || entry.statistics().isEmpty() || entry.statistics().get(0) == null) {
                continue;
            }

            PlayerStatistics stats = entry.statistics().get(0);
            Games games = stats.games();
            String name = entry.player().name();
            Double rating = games == null ? null : MatchDetails.number(games.rating());
            if (rating != null && rating <= 0) {
                rating = null;
            }

            // Puanı olmayan ama oynamış oyuncu puansız tutulur (saha 11 kişiyle çizilsin); hiç oynamayan atlanır.
            if (name == null || name.isBlank() || games == null || (rating == null && (games.minutes() == null || games.minutes() <= 0))) {
                continue;
            }

            Goals goals = stats.goals();
            list.add(new PlayerRating(entry.player().id(), name, entry.player().photo(), position(games.position()), games.number(), games.minutes(),
                rating == null ? null : roundToEven(rating, 1), Boolean.TRUE.equals(games.substitute()), Boolean.TRUE.equals(games.captain()),
                goals == null || goals.total() == null ? 0 : goals.total(), goals == null || goals.assists() == null ? 0 : goals.assists(),
                null, null, false));
        }

        return list;
    }

    /**
     * Maç olaylarından oyuncu değişikliği ve atılma işaretleri; v1'deki ApplyEvents.
     * Değişiklikte çıkan (relatedId) SubbedOff, giren (playerId) SubbedOn; kırmızı kart / ikinci sarıda SentOff. Numarasız olay atlanır.
     *
     * @param ratings Puanlar
     * @param events Olaylar
     * @return İşaretli puanlar
     */
    public static MatchPlayerRatings applyEvents(MatchPlayerRatings ratings, List<MatchEvent> events) {
        Map<Integer, Integer> off = new HashMap<>();
        Map<Integer, Integer> on = new HashMap<>();
        Set<Integer> sentOff = new HashSet<>();
        for (MatchEvent event : events) {
            if (EventTypes.SUBSTITUTION.equals(event.type())) {
                if (event.relatedId() != null) {
                    off.putIfAbsent(event.relatedId(), event.minute());
                }

                if (event.playerId() != null) {
                    on.putIfAbsent(event.playerId(), event.minute());
                }
            } else if ((EventTypes.RED_CARD.equals(event.type()) || EventTypes.SECOND_YELLOW.equals(event.type())) && event.playerId() != null) {
                sentOff.add(event.playerId());
            }
        }

        if (off.isEmpty() && on.isEmpty() && sentOff.isEmpty()) {
            return ratings;
        }

        Function<List<PlayerRating>, List<PlayerRating>> mark = players -> players.stream()
            .map(p -> p.playerId() == null ? p : p.withMarks(off.getOrDefault(p.playerId(), p.subbedOff()), on.getOrDefault(p.playerId(), p.subbedOn()),
                p.sentOff() || sentOff.contains(p.playerId())))
            .toList();

        return new MatchPlayerRatings(mark.apply(ratings.home()), mark.apply(ratings.away()), ratings.homeFormation(), ratings.awayFormation());
    }

    /**
     * Kısaltılmış adlar ("J. Oblak") takım kadrosunun açılmış adlarıyla değiştirilir.
     *
     * @param players Oyuncular
     * @param names Numara => açılmış ad
     * @return Oyuncular
     */
    public static List<PlayerRating> withFullNames(List<PlayerRating> players, Map<Integer, String> names) {
        return players.stream().map(p -> p.playerId() != null && names.containsKey(p.playerId()) ? p.withName(names.get(p.playerId())) : p).toList();
    }

    /**
     * players?team=&season= => numara => açılmış ad; v1'deki ParsePlayerNames.
     *
     * @param response Cevap
     * @return Adlar
     */
    public static Map<Integer, String> playerNames(SquadPlayersResponse response) {
        Map<Integer, String> names = new LinkedHashMap<>();
        if (response == null || response.response() == null) {
            return names;
        }

        for (SquadPlayerEntry entry : response.response()) {
            if (entry == null || entry.player() == null || entry.player().id() == null) {
                continue;
            }

            String name = fullName(entry.player().name(), entry.player().firstname());
            if (name != null) {
                names.putIfAbsent(entry.player().id(), name);
            }
        }

        return names;
    }

    /**
     * "O. Buruk" + firstname "Okan" => "Okan Buruk"; v1'deki CoachName (oyuncu adlarında da kullanılır).
     * Yalnızca kısaltılmış ilk ad açılır; baş harf tutmazsa ya da ad kısaltma değilse olduğu gibi kalır.
     *
     * @param name Ad
     * @param firstName İlk ad
     * @return Açılmış ad; ad boşsa null
     */
    public static String fullName(String name, String firstName) {
        String trimmed = name == null ? "" : name.trim();
        if (trimmed.isEmpty()) {
            return null;
        }

        int dot = trimmed.indexOf(". ");
        String first = null;
        if (firstName != null) {
            for (String word : firstName.trim().split(" ")) {
                if (!word.isEmpty()) {
                    first = word;
                    break;
                }
            }
        }

        if (dot != 1 || first == null || first.length() < 2 || Character.toUpperCase(first.charAt(0)) != Character.toUpperCase(trimmed.charAt(0))) {
            return trimmed;
        }

        String surname = trimmed.substring(dot + 2).trim();

        return surname.isEmpty() ? trimmed : first + " " + surname;
    }

    private static TeamPlayers find(List<TeamPlayers> teams, Integer teamId) {
        if (teamId == null) {
            return null;
        }

        return teams.stream().filter(team -> team != null && team.team() != null && teamId.equals(team.team().id())).findFirst().orElse(null);
    }

    private static TeamLineup lineup(List<TeamLineup> lineups, String team) {
        return lineups == null ? null : lineups.stream().filter(lineup -> team.equals(lineup.team())).findFirst().orElse(null);
    }

    private static String position(String position) {
        if (position == null) {
            return null;
        }

        return switch (position.trim().toUpperCase(Locale.ROOT)) {
            case "G" -> "Goalkeeper";
            case "D" -> "Defender";
            case "M" -> "Midfielder";
            case "F" -> "Attacker";
            default -> null;
        };
    }

    private static int positionRank(String position) {
        if (position == null) {
            return 4;
        }

        return switch (position) {
            case "Goalkeeper" -> 0;
            case "Defender" -> 1;
            case "Midfielder" -> 2;
            case "Attacker" -> 3;
            default -> 4;
        };
    }

    private static double roundToEven(double value, int digits) {
        // C# Math.Round varsayılanı (çifte yuvarlama).
        return new BigDecimal(value).setScale(digits, RoundingMode.HALF_EVEN).doubleValue();
    }
}
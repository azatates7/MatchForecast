package com.matchforecast.backendv2.forecasts.engine;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.Set;
import java.util.TreeSet;
import java.util.function.ToIntFunction;
import java.util.stream.Collectors;

import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.forecast.KeyPlayer;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.TeamLineup;

/**
 * Takımın öne çıkan oyuncuları ve rotasyon (resmi 11'de olmayan düzenli oyuncular); v1'deki RecentForm.KeyPlayers ve RestedRegulars ile aynı kurallar.
 */
public final class KeyPlayers {

    public static final String TOP_SCORER = "topScorer";
    public static final String TOP_ASSISTER = "topAssister";
    public static final String TOP_TACKLER = "topTackler";
    public static final String TOP_INTERCEPTOR = "topInterceptor";
    public static final String TOP_DRIBBLER = "topDribbler";

    private static final int MAX_REGULARS = 11;
    private static final int MAX_SCORERS = 3;
    // Düzenli oyuncu: takımın maçlarının en az yarısında (ve en az 3 maçta) ilk 11'de başlamış.
    private static final double REGULAR_SHARE = 0.5;
    private static final int MIN_REGULAR_STARTS = 3;
    // Rotasyon en az bu kadar düzenli oyuncu ve resmi 11'de en az bu kadar numarası bilinen oyuncuyla ölçülür.
    private static final int MIN_REGULARS = 6;
    private static final int MIN_KNOWN_STARTERS = 9;

    private KeyPlayers() {
    }

    /**
     * İlk 11'de en çok başlayan 11 oyuncu, en çok gol + asist yapan 3 oyuncu ve alan liderleri; aynı oyuncu bir kez yazılır.
     * Alan liderleri (en golcü, en çok asist, top kapma, top kesme, çalım) roles'ta işaretlenir; değeri 0 olan alanda lider yoktur.
     *
     * @param stats Takımın oyuncularının sezon istatistiği
     * @return Öne çıkan oyuncular; istatistik yoksa null
     */
    public static List<KeyPlayer> of(List<PlayerSeasonStats> stats) {
        if (stats.isEmpty()) {
            return null;
        }

        int teamMatches = stats.stream().mapToInt(PlayerSeasonStats::appearances).max().orElse(0);
        Map<Integer, List<String>> leaders = new HashMap<>();
        lead(stats, leaders, TOP_SCORER, PlayerSeasonStats::goals);
        lead(stats, leaders, TOP_ASSISTER, PlayerSeasonStats::assists);
        lead(stats, leaders, TOP_TACKLER, PlayerSeasonStats::tackles);
        lead(stats, leaders, TOP_INTERCEPTOR, PlayerSeasonStats::interceptions);
        lead(stats, leaders, TOP_DRIBBLER, PlayerSeasonStats::dribbles);

        List<PlayerSeasonStats> ordered = new ArrayList<>();
        stats.stream()
            .filter(s -> s.starts() > 0)
            .sorted(Comparator.comparingInt(PlayerSeasonStats::starts).thenComparingInt(PlayerSeasonStats::minutes).reversed())
            .limit(MAX_REGULARS)
            .forEach(ordered::add);
        stats.stream()
            .filter(s -> s.goals() + s.assists() > 0)
            .sorted(Comparator.comparingInt((PlayerSeasonStats s) -> s.goals() + s.assists()).thenComparingInt(PlayerSeasonStats::goals).reversed())
            .limit(MAX_SCORERS)
            .forEach(ordered::add);
        stats.stream().filter(s -> leaders.containsKey(s.playerId())).forEach(ordered::add);

        Map<Integer, KeyPlayer> players = new LinkedHashMap<>();
        for (PlayerSeasonStats s : ordered) {
            players.putIfAbsent(s.playerId(), new KeyPlayer(s.playerId(), s.name(), s.starts(), teamMatches, s.goals(), s.assists(), s.rating(),
                leaders.get(s.playerId())));
        }

        return List.copyOf(players.values());
    }

    private static void lead(List<PlayerSeasonStats> stats, Map<Integer, List<String>> leaders, String role, ToIntFunction<PlayerSeasonStats> value) {
        PlayerSeasonStats top = stats.stream()
            .sorted(Comparator.comparingInt(value).thenComparingInt(PlayerSeasonStats::minutes).reversed())
            .findFirst()
            .orElseThrow();
        if (value.applyAsInt(top) > 0) {
            leaders.computeIfAbsent(top.playerId(), key -> new ArrayList<>()).add(role);
        }
    }

    /**
     * İlk 11'de olmayan düzenli oyuncular (rotasyon); sakat / cezalı listesinde olanlar sayılmaz.
     * Eşleştirme oyuncu numarasıyla; 11'de numarası bilinen oyuncu 9'dan azsa ya da düzenli oyuncu 6'dan azsa ölçülmez.
     *
     * @param form Takımın form satırı (keyPlayers)
     * @param lineup Takımın bu maçtaki ilk 11'i; null olabilir
     * @param kind Yalnızca bu türdeki 11 kullanılır (TeamLineup sabitleri)
     * @param absences Takımın eksik oyuncuları
     * @return Dinlendirilen oyuncuların adları (en çok başlayan önce); ölçülemiyorsa null, rotasyon yoksa boş liste
     */
    public static List<String> rested(TeamForm form, TeamLineup lineup, String kind, List<TeamAbsence> absences) {
        if (form.keyPlayers() == null || form.keyPlayers().isEmpty() || lineup == null || !kind.equals(lineup.kind())) {
            return null;
        }

        Set<Integer> starters = lineup.players().stream().map(LineupPlayer::playerId).filter(Objects::nonNull).collect(Collectors.toCollection(HashSet::new));
        List<KeyPlayer> regulars = form.keyPlayers().stream()
            .filter(p -> p.starts() >= Math.max(MIN_REGULAR_STARTS, p.teamMatches() * REGULAR_SHARE))
            .sorted(Comparator.comparingInt(KeyPlayer::starts).reversed())
            .limit(MAX_REGULARS)
            .toList();
        if (starters.size() < MIN_KNOWN_STARTERS || regulars.size() < MIN_REGULARS) {
            return null;
        }

        Set<Integer> absentIds = absences.stream().map(TeamAbsence::playerId).filter(Objects::nonNull).collect(Collectors.toCollection(HashSet::new));
        Set<String> absentNames = absences.stream().map(TeamAbsence::player).filter(Objects::nonNull)
            .collect(Collectors.toCollection(() -> new TreeSet<>(String.CASE_INSENSITIVE_ORDER)));

        return regulars.stream()
            .filter(p -> !starters.contains(p.playerId()) && !absentIds.contains(p.playerId()) && !absentNames.contains(p.name()))
            .map(KeyPlayer::name)
            .toList();
    }
}

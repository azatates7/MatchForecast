package com.matchforecast.backendv2.matches;

import java.util.ArrayList;
import java.util.List;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.matchforecast.backendv2.matches.MatchDataParsers.NamedRef;

/**
 * Oyuncunun bu takımdaki sezon istatistiği; v1'deki PlayerSeasonStats.
 *
 * @param playerId Oyuncu numarası
 * @param name Ad (kısaltma açılmış)
 * @param appearances Oynadığı maç
 * @param starts İlk 11'de başladığı maç
 * @param minutes Dakika
 * @param goals Gol
 * @param assists Asist
 * @param rating Maç sayısına göre ağırlıklı ortalama puan; yoksa null
 * @param tackles Top kapma
 * @param interceptions Top kesme
 * @param dribbles Başarılı çalım
 * @param penaltiesScored Penaltıdan attığı gol; takımın penaltıcısı bundan bulunur
 * @param penaltiesMissed Kaçırdığı penaltı
 */
public record PlayerSeasonStats(int playerId, String name, int appearances, int starts, int minutes, int goals, int assists, Double rating,
                                int tackles, int interceptions, int dribbles, int penaltiesScored, int penaltiesMissed) {

    /**
     * Penaltı golü olmayan oyuncu.
     */
    public PlayerSeasonStats(int playerId, String name, int appearances, int starts, int minutes, int goals, int assists, Double rating, int tackles,
                             int interceptions, int dribbles) {
        this(playerId, name, appearances, starts, minutes, goals, assists, rating, tackles, interceptions, dribbles, 0, 0);
    }

    // ---------- players?team=&season= cevabı ----------

    /**
     * @param team Takım
     * @param games Maç sayıları
     * @param goals Gol / asist
     * @param tackles Savunma
     * @param dribbles Çalım
     * @param penalty Penaltılar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Entry(NamedRef team, Games games, PlayerRatings.Goals goals, Tackles tackles, Dribbles dribbles, Penalty penalty) {
    }

    /**
     * @param scored Penaltıdan attığı gol
     * @param missed Kaçırdığı penaltı
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Penalty(Integer scored, Integer missed) {
    }

    /**
     * @param appearences Oynadığı maç (API'deki yazım)
     * @param lineups İlk 11'de başladığı maç
     * @param minutes Dakika
     * @param rating Ortalama puan ("7.300000")
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Games(Integer appearences, Integer lineups, Integer minutes, Object rating) {
    }

    /**
     * @param total Top kapma
     * @param interceptions Top kesme
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Tackles(Integer total, Integer interceptions) {
    }

    /**
     * @param success Başarılı çalım
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Dribbles(Integer success) {
    }

    /**
     * Yalnızca bu takımın satırları toplanır (sezon içinde takım değiştiren oyuncuda eski takım sayılmaz); hiç maçı olmayan oyuncu atlanır.
     *
     * @param response Cevap
     * @param teamId Takım
     * @return Oyuncular
     */
    static List<PlayerSeasonStats> parse(PlayerRatings.SquadPlayersResponse response, int teamId) {
        List<PlayerSeasonStats> result = new ArrayList<>();
        if (response == null || response.response() == null) {
            return result;
        }

        for (PlayerRatings.SquadPlayerEntry item : response.response()) {
            if (item == null || item.player() == null || item.player().id() == null || item.statistics() == null) {
                continue;
            }

            String name = PlayerRatings.fullName(item.player().name(), item.player().firstname());
            PlayerSeasonStats stats = name == null ? null : sum(item.player().id(), name, item.statistics(), teamId);
            if (stats != null) {
                result.add(stats);
            }
        }

        return result;
    }

    private static PlayerSeasonStats sum(int playerId, String name, List<Entry> entries, int teamId) {
        int appearances = 0;
        int starts = 0;
        int minutes = 0;
        int goals = 0;
        int assists = 0;
        int tackles = 0;
        int interceptions = 0;
        int dribbles = 0;
        int penalties = 0;
        int missedPenalties = 0;
        double ratingSum = 0;
        int rated = 0;
        for (Entry entry : entries) {
            if (entry == null || entry.team() == null || entry.team().id() == null || entry.team().id() != teamId) {
                continue;
            }

            if (entry.games() != null) {
                int played = number(entry.games().appearences());
                appearances += played;
                starts += number(entry.games().lineups());
                minutes += number(entry.games().minutes());
                Double rating = MatchDetails.number(entry.games().rating());
                if (played > 0 && rating != null) {
                    ratingSum += rating * played;
                    rated += played;
                }
            }

            if (entry.goals() != null) {
                goals += number(entry.goals().total());
                assists += number(entry.goals().assists());
            }

            if (entry.tackles() != null) {
                tackles += number(entry.tackles().total());
                interceptions += number(entry.tackles().interceptions());
            }

            if (entry.dribbles() != null) {
                dribbles += number(entry.dribbles().success());
            }

            if (entry.penalty() != null) {
                penalties += number(entry.penalty().scored());
                missedPenalties += number(entry.penalty().missed());
            }
        }

        if (appearances == 0) {
            return null;
        }

        // C# Math.Round(değer, 2) gibi yarımlar çifte yuvarlanır.
        Double average = rated == 0 ? null : Double.valueOf(Math.rint(ratingSum / rated * 100) / 100);

        return new PlayerSeasonStats(playerId, name, appearances, starts, minutes, goals, assists, average, tackles, interceptions, dribbles,
            penalties, missedPenalties);
    }

    private static int number(Integer value) {
        return value == null ? 0 : value;
    }
}

package com.matchforecast.backendv2.forecasts.engine;

import java.time.LocalDate;
import java.util.List;

import com.matchforecast.backendv2.matches.MatchData.TeamNextMatch;
import com.matchforecast.backendv2.matches.MatchData.TeamRecentMatch;

/**
 * Takımın bu sezonki güncel formu; v1'deki TeamForm ile aynı alanlar ve sıra (aynı JSON adları).
 * Team dışındaki her alan bulunamadıysa null'dır (uydurulmaz).
 * VenueForm, streaks, keyPlayers ve xG alanları yalnızca ekranda kullanılır, isteme girmez.
 *
 * @param team Takımın fikstürdeki adı
 * @param last5 Son 5 resmi maç, en yeni önce (ör. "WWDLW")
 * @param leaguePosition Puan durumundaki sıra
 * @param venueMatches Bu maçtaki sahada (ev sahibi için iç saha, deplasman için deplasman) oynadığı maç
 * @param venueGoalsFor O sahada maç başına attığı gol
 * @param venueGoalsAgainst O sahada maç başına yediği gol
 * @param lastMatchDate Bu maçtan önceki son resmi maçın günü (dinlenme süresi için)
 * @param lastMatchCompetition O maçın turnuvası
 * @param squadValueEur Kadro piyasa değeri (euro); isteme yalnızca UEFA maçlarında girer
 * @param recent Son 5 maç (rakip ve skorla); biri eksikse null
 * @param previousMeeting Eleme turunda iki ayaklı eşleşmenin ilk maçı, ev sahibinin gözünden; yalnızca ev sahibinin satırında
 * @param points Puan
 * @param played Oynanan maç
 * @param pointsToLeader Lidere puan farkı (0 = lider)
 * @param relegationMargin Küme düşme bölgesine göre puan farkı; bölgedeyse negatif, tabloda bölge yoksa null
 * @param zone Satırdaki bölge açıklaması (ör. "Promotion - Champions League")
 * @param venueForm Bu maçtaki sahada oynadığı son 5 lig maçı, en yeni önce (ör. "WDW")
 * @param streaks Bu maçtan önceki seriler
 * @param keyPlayers Öne çıkan oyuncular (KeyPlayers)
 * @param nextMatch Bu maçtan sonraki ilk resmi maç
 * @param restedRegulars Resmi 11'de olmayan düzenli oyuncular; ölçülemediyse null, rotasyon yoksa boş liste
 * @param xgFor Son maçlarda ürettiği ortalama xG (RecentXg)
 * @param xgAgainst Son maçlarda rakibe verdiği ortalama xG
 * @param xgMatches XG ortalamasına giren maç sayısı
 */
public record TeamForm(String team, String last5, Integer leaguePosition, Integer venueMatches, Double venueGoalsFor,
                       Double venueGoalsAgainst, LocalDate lastMatchDate, String lastMatchCompetition, Long squadValueEur,
                       List<TeamRecentMatch> recent, TeamRecentMatch previousMeeting, Integer points, Integer played,
                       Integer pointsToLeader, Integer relegationMargin, String zone, String venueForm, FormStreaks streaks,
                       List<KeyPlayer> keyPlayers, TeamNextMatch nextMatch, List<String> restedRegulars, Double xgFor, Double xgAgainst,
                       Integer xgMatches) {

    /**
     * Sonradan hesaplanan alanlar (saha formu, seriler, oyuncular, rotasyon, xG) olmadan form satırı.
     */
    public TeamForm(String team, String last5, Integer leaguePosition, Integer venueMatches, Double venueGoalsFor, Double venueGoalsAgainst,
                    LocalDate lastMatchDate, String lastMatchCompetition, Long squadValueEur, List<TeamRecentMatch> recent,
                    TeamRecentMatch previousMeeting, Integer points, Integer played, Integer pointsToLeader, Integer relegationMargin,
                    String zone, TeamNextMatch nextMatch) {
        this(team, last5, leaguePosition, venueMatches, venueGoalsFor, venueGoalsAgainst, lastMatchDate, lastMatchCompetition, squadValueEur,
            recent, previousMeeting, points, played, pointsToLeader, relegationMargin, zone, null, null, null, nextMatch, null, null, null, null);
    }

    /**
     * Bu maçtan önceki seriler (en çok son 10 maç geriye sayılır).
     *
     * @param wins Üst üste galibiyet
     * @param unbeaten Yenilmezlik
     * @param scoring Gol atma
     * @param cleanSheets Gol yememe
     * @param winless Galibiyetsizlik
     * @param conceding Gol yeme
     */
    public record FormStreaks(int wins, int unbeaten, int scoring, int cleanSheets, int winless, int conceding) {
    }

    /**
     * @param playerId Oyuncu numarası
     * @param name Ad
     * @param starts İlk 11'de başladığı maç
     * @param teamMatches Takımın maç sayısı
     * @param goals Gol
     * @param assists Asist
     * @param rating Ortalama puan; yoksa null
     * @param roles Lideri olduğu alanlar (KeyPlayers.TOP_*); yoksa null
     */
    public record KeyPlayer(int playerId, String name, int starts, int teamMatches, int goals, int assists, Double rating, List<String> roles) {
    }

    /**
     * @param form Saha formu
     * @param newStreaks Seriler
     * @return Saha formu ve serileri değiştirilmiş kopya
     */
    TeamForm withStreaks(String form, FormStreaks newStreaks) {
        return copy(form, newStreaks, keyPlayers, restedRegulars, xgFor, xgAgainst, xgMatches);
    }

    /**
     * @param players Öne çıkan oyuncular
     * @return Oyuncuları değiştirilmiş kopya
     */
    public TeamForm withKeyPlayers(List<KeyPlayer> players) {
        return copy(venueForm, streaks, players, restedRegulars, xgFor, xgAgainst, xgMatches);
    }

    /**
     * @param rested Dinlendirilen düzenli oyuncular
     * @return Rotasyonu değiştirilmiş kopya
     */
    public TeamForm withRestedRegulars(List<String> rested) {
        return copy(venueForm, streaks, keyPlayers, rested, xgFor, xgAgainst, xgMatches);
    }

    /**
     * @param xg Son maçların xG ortalaması
     * @return XG alanları değiştirilmiş kopya
     */
    public TeamForm withRecentXg(RecentXg.Result xg) {
        return copy(venueForm, streaks, keyPlayers, restedRegulars, xg.scored(), xg.conceded(), xg.matches());
    }

    /**
     * Kayıtlı tahminin formu güncellenirken yeni veriden hesaplanamayan alanlar kayıttan korunur.
     *
     * @param stored Kayıttaki satır; yoksa null
     * @return Eksikleri kayıttan tamamlanmış kopya
     */
    public TeamForm withFallback(TeamForm stored) {
        if (stored == null) {
            return this;
        }

        // Puan durumu ve seri alanları birlikte hesaplanır: biri bile yeniyse gruptaki null gerçek değerdir.
        TeamForm table = points == null ? stored : this;
        TeamForm series = streaks == null ? stored : this;
        TeamForm xg = xgMatches == null ? stored : this;

        return new TeamForm(team, last5, leaguePosition, venueMatches, venueGoalsFor, venueGoalsAgainst, lastMatchDate, lastMatchCompetition,
            squadValueEur, recent, previousMeeting == null ? stored.previousMeeting : previousMeeting, table.points, table.played,
            table.pointsToLeader, table.relegationMargin, table.zone, series.venueForm, series.streaks,
            keyPlayers == null ? stored.keyPlayers : keyPlayers, nextMatch == null ? stored.nextMatch : nextMatch,
            restedRegulars == null ? stored.restedRegulars : restedRegulars, xg.xgFor, xg.xgAgainst, xg.xgMatches);
    }

    private TeamForm copy(String form, FormStreaks newStreaks, List<KeyPlayer> players, List<String> rested, Double scored, Double conceded,
                          Integer matches) {
        return new TeamForm(team, last5, leaguePosition, venueMatches, venueGoalsFor, venueGoalsAgainst, lastMatchDate, lastMatchCompetition,
            squadValueEur, recent, previousMeeting, points, played, pointsToLeader, relegationMargin, zone, form, newStreaks, players, nextMatch,
            rested, scored, conceded, matches);
    }
}
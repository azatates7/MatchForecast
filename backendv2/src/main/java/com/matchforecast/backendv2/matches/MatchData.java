package com.matchforecast.backendv2.matches;

import java.time.OffsetDateTime;
import java.time.ZoneId;
import java.util.List;

/**
 * Tahmin girdisi olarak kullanılan maç verileri; v1'deki modellerle aynı alanlar ve aynı JSON adları (camelCase).
 */
public final class MatchData {

    private MatchData() {
    }

    /**
     * Takımın oynanmış bir maçı, takımın gözünden (v1'deki TeamRecentMatch).
     *
     * @param kickoff Başlama zamanı
     * @param competition Turnuva adı
     * @param result W / D / L (uzatma ve penaltıda kazanan W)
     * @param fixtureId Maç numarası
     * @param opponent Rakip
     * @param isHome Takım ev sahibi miydi
     * @param goalsFor Attığı gol
     * @param goalsAgainst Yediği gol
     * @param venueCity Statın şehri
     * @param travel Seyahat (home / bus / plane); istem aşamasında hesaplanır, burada null
     * @param isLeague Ulusal lig maçıysa true, kupa / Avrupa / milli maçsa false; tur bilinmiyorsa null
     * @param leagueId Turnuvanın API-Football numarası; bilinmiyorsa null
     * @param season Turnuvanın sezonu; bilinmiyorsa null
     */
    public record TeamRecentMatch(OffsetDateTime kickoff, String competition, String result, int fixtureId, String opponent, Boolean isHome,
                                  Integer goalsFor, Integer goalsAgainst, String venueCity, String travel, Boolean isLeague, Integer leagueId, Integer season) {

        /**
         * Turu bilinmeyen maç.
         */
        public TeamRecentMatch(OffsetDateTime kickoff, String competition, String result, int fixtureId, String opponent, Boolean isHome,
                               Integer goalsFor, Integer goalsAgainst, String venueCity, String travel) {
            this(kickoff, competition, result, fixtureId, opponent, isHome, goalsFor, goalsAgainst, venueCity, travel, null, null, null);
        }

        /**
         * Turnuva numarası bilinmeyen maç.
         */
        public TeamRecentMatch(OffsetDateTime kickoff, String competition, String result, int fixtureId, String opponent, Boolean isHome,
                               Integer goalsFor, Integer goalsAgainst, String venueCity, String travel, Boolean isLeague) {
            this(kickoff, competition, result, fixtureId, opponent, isHome, goalsFor, goalsAgainst, venueCity, travel, isLeague, null, null);
        }

        /**
         * @param newTravel Seyahat türü
         * @return Seyahati değiştirilmiş kopya
         */
        public TeamRecentMatch withTravel(String newTravel) {
            return new TeamRecentMatch(kickoff, competition, result, fixtureId, opponent, isHome, goalsFor, goalsAgainst, venueCity, newTravel,
                isLeague, leagueId, season);
        }

        /**
         * @param zone Saat dilimi
         * @return Başlama zamanı verilen dilimde olan kopya (önbellekten okunan değer UTC'ye çevrilmiş gelir)
         */
        public TeamRecentMatch withKickoffIn(ZoneId zone) {
            return new TeamRecentMatch(kickoff.atZoneSameInstant(zone).toOffsetDateTime(), competition, result, fixtureId, opponent, isHome,
                goalsFor, goalsAgainst, venueCity, travel, isLeague, leagueId, season);
        }
    }

    /**
     * Takımın sonraki maçı, takımın gözünden (v1'deki TeamNextMatch).
     *
     * @param kickoff Başlama zamanı
     * @param competition Turnuva adı
     * @param fixtureId Maç numarası
     * @param opponent Rakip
     * @param isHome Takım ev sahibi mi
     */
    public record TeamNextMatch(OffsetDateTime kickoff, String competition, int fixtureId, String opponent, Boolean isHome) {

        /**
         * @param zone Saat dilimi
         * @return Başlama zamanı verilen dilimde olan kopya
         */
        public TeamNextMatch withKickoffIn(ZoneId zone) {
            return new TeamNextMatch(kickoff.atZoneSameInstant(zone).toOffsetDateTime(), competition, fixtureId, opponent, isHome);
        }
    }

    /**
     * İlk 11'deki oyuncu (v1'deki LineupPlayer).
     *
     * @param name Ad
     * @param number Forma numarası
     * @param position Goalkeeper / Defender / Midfielder / Attacker
     * @param playerId Oyuncu numarası
     * @param photo Fotoğraf adresi
     */
    public record LineupPlayer(String name, Integer number, String position, Integer playerId, String photo) {
    }

    /**
     * Takımın ilk 11'i (v1'deki TeamLineup).
     *
     * @param team Takım
     * @param formation Diziliş (ör. "4-2-3-1")
     * @param players 11 oyuncu
     * @param kind Official (resmi) / Probable (muhtemel)
     * @param coach Teknik direktör
     * @param substitutes Resmi maç kadrosundaki yedekler; muhtemel 11'de ya da API yedek vermediyse null
     */
    public record TeamLineup(String team, String formation, List<LineupPlayer> players, String kind, String coach, List<LineupPlayer> substitutes) {

        public static final String OFFICIAL = "Official";
        public static final String PROBABLE = "Probable";

        /**
         * Yedekleri bilinmeyen kadro.
         */
        public TeamLineup(String team, String formation, List<LineupPlayer> players, String kind, String coach) {
            this(team, formation, players, kind, coach, null);
        }
    }

    /**
     * Puan durumundaki iç saha / deplasman bölümü (v1'deki VenueRecord).
     *
     * @param played Oynanan
     * @param goalsFor Atılan
     * @param goalsAgainst Yenilen
     */
    public record VenueRecord(int played, int goalsFor, int goalsAgainst) {
    }

    /**
     * Puan durumu satırı (v1'deki StandingRow; canlı alanlar ekranda kullanılır, burada hep null).
     *
     * @param rank Sıra
     * @param teamId Takım numarası
     * @param team Takım
     * @param logo Logo adresi
     * @param played Oynanan
     * @param win Galibiyet
     * @param draw Beraberlik
     * @param lose Mağlubiyet
     * @param goalsFor Atılan
     * @param goalsAgainst Yenilen
     * @param goalsDiff Averaj
     * @param points Puan
     * @param form Son maçlar (ör. "WWDLW")
     * @param description Bölge (ör. "Champions League")
     * @param liveScore Canlı skor
     * @param liveVs Canlı rakip
     * @param liveMinute Canlı dakika
     * @param rankChange Canlı sıra değişimi
     * @param home İç saha
     * @param away Deplasman
     */
    public record StandingRow(int rank, Integer teamId, String team, String logo, int played, int win, int draw, int lose, int goalsFor,
                              int goalsAgainst, int goalsDiff, int points, String form, String description, String liveScore, String liveVs,
                              Integer liveMinute, Integer rankChange, VenueRecord home, VenueRecord away) {
    }

    /**
     * Maçın grubunun puan durumu (v1'deki LeagueStandings).
     *
     * @param league Lig adı
     * @param group Grup adı (lig adını tekrarlıyorsa null)
     * @param rows Satırlar (sıraya göre)
     * @param live Canlı skorlar işlendi mi
     */
    public record LeagueStandings(String league, String group, List<StandingRow> rows, boolean live) {
    }

    /**
     * Önbellekteki puan durumu: ligin tüm grupları (v1'deki CachedStandings).
     *
     * @param league Lig adı
     * @param groups Gruplar
     */
    public record CachedStandings(String league, List<StandingGroup> groups) {
    }

    /**
     * @param name Grup adı
     * @param rows Satırlar
     */
    public record StandingGroup(String name, List<StandingRow> rows) {
    }

    /**
     * Seçeneğin piyasa fiyatı (bahis şirketlerinin ortalaması; v1'deki MarketPrice).
     *
     * @param probability Marjı çıkarılmış olasılık (0-1)
     * @param averageOdd Ortalama oran
     */
    public record MarketPrice(double probability, double averageOdd) {
    }

    /**
     * Maçın bahis oranları (v1'deki MarketOdds).
     *
     * @param bookmakers Maç sonucu oranı bulunan bahis şirketi sayısı; 0 = oran yok
     * @param home Maç sonucu ev sahibi
     * @param draw Beraberlik
     * @param away Deplasman
     * @param over25 2,5 gol üstü
     * @param bttsYes Karşılıklı gol var
     * @param firstHalfHome İlk yarı ev sahibi
     * @param firstHalfDraw İlk yarı beraberlik
     * @param firstHalfAway İlk yarı deplasman
     */
    public record MarketOdds(int bookmakers, MarketPrice home, MarketPrice draw, MarketPrice away, MarketPrice over25, MarketPrice bttsYes,
                             MarketPrice firstHalfHome, MarketPrice firstHalfDraw, MarketPrice firstHalfAway) {

        public static final MarketOdds EMPTY = new MarketOdds(0, null, null, null, null, null, null, null, null);
    }
}
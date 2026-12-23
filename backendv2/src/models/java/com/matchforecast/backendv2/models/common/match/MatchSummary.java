package com.matchforecast.backendv2.models.common.match;

import java.time.OffsetDateTime;
import java.time.ZoneId;

/**
 * Maç özeti; v1'deki MatchSummary ile aynı alanlar ve aynı JSON adları (camelCase), frontend iki API'yi aynı şekilde okur.
 *
 * @param id API-Football maç numarası (fixture.id)
 * @param kickoff Başlama zamanı (İstanbul saati ve ofsetiyle)
 * @param league Lig adı
 * @param country Ülke
 * @param homeTeam Ev sahibi
 * @param awayTeam Deplasman
 * @param status API-Football durum kodu (NS, 1H, HT, FT...)
 * @param elapsed Oynanan dakika; başlamadıysa null
 * @param elapsedExtra Uzatma dakikası (45+2'deki 2); yoksa null
 * @param referee Hakem adı (ülke eki atılmış); açıklanmadıysa null
 * @param homeGoals Ev sahibi golü; başlamadıysa null
 * @param awayGoals Deplasman golü; başlamadıysa null
 * @param homeTeamId Ev sahibi takım numarası
 * @param awayTeamId Deplasman takım numarası
 * @param halftimeHome İlk yarı skoru (ev); ilk yarı bitmediyse null
 * @param halftimeAway İlk yarı skoru (deplasman); ilk yarı bitmediyse null
 * @param venueName Stat adı
 * @param venueCity Statın şehri (ülke eki atılmış)
 * @param refereeCountry Hakemin ülkesinin bayrak kodu (ör. "tr", "gb-eng")
 * @param leagueId API-Football lig numarası
 * @param season Sezon (ör. 2026)
 * @param round Turnuva aşaması (ör. "Regular Season - 15")
 */
public record MatchSummary(
    int id,
    OffsetDateTime kickoff,
    String league,
    String country,
    String homeTeam,
    String awayTeam,
    String status,
    Integer elapsed,
    Integer elapsedExtra,
    String referee,
    Integer homeGoals,
    Integer awayGoals,
    Integer homeTeamId,
    Integer awayTeamId,
    Integer halftimeHome,
    Integer halftimeAway,
    String venueName,
    String venueCity,
    String refereeCountry,
    Integer leagueId,
    Integer season,
    String round) {

    /**
     * Başlama zamanını aynı an kalacak şekilde verilen saat dilimine çevirir.
     * JSON okuyucu zamanları UTC'ye çevirdiği için önbellekten okunan maçlar bununla yine İstanbul ofsetine (+03:00) getirilir; yanıt v1 ile aynı görünür.
     *
     * @param zone Saat dilimi
     * @return Kopya
     */
    public MatchSummary withKickoffIn(ZoneId zone) {
        return new MatchSummary(id, kickoff.atZoneSameInstant(zone).toOffsetDateTime(), league, country, homeTeam, awayTeam, status,
            elapsed, elapsedExtra, referee, homeGoals, awayGoals, homeTeamId, awayTeamId, halftimeHome, halftimeAway,
            venueName, venueCity, refereeCountry, leagueId, season, round);
    }

    /**
     * @param newReferee Hakem
     * @param newCountry Hakemin ülkesinin bayrak kodu
     * @return Değiştirilmiş kopya
     */
    public MatchSummary withReferee(String newReferee, String newCountry) {
        return new MatchSummary(id, kickoff, league, country, homeTeam, awayTeam, status, elapsed, elapsedExtra, newReferee, homeGoals, awayGoals,
            homeTeamId, awayTeamId, halftimeHome, halftimeAway, venueName, venueCity, newCountry, leagueId, season, round);
    }
}

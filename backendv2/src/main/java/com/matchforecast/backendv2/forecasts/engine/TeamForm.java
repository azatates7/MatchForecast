package com.matchforecast.backendv2.forecasts.engine;

import java.time.LocalDate;
import java.util.List;

import com.matchforecast.backendv2.matches.MatchData.TeamNextMatch;
import com.matchforecast.backendv2.matches.MatchData.TeamRecentMatch;

/**
 * Takımın bu sezonki güncel formu; v1'deki TeamForm'un tahmin istemine giren alanları (aynı JSON adları).
 * Team dışındaki her alan bulunamadıysa null'dır (uydurulmaz).
 * V1'in yalnızca ekranda kullandığı venueForm, streaks, keyPlayers ve restedRegulars henüz üretilmiyor.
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
 * @param nextMatch Bu maçtan sonraki ilk resmi maç
 */
public record TeamForm(String team, String last5, Integer leaguePosition, Integer venueMatches, Double venueGoalsFor,
                       Double venueGoalsAgainst, LocalDate lastMatchDate, String lastMatchCompetition, Long squadValueEur,
                       List<TeamRecentMatch> recent, TeamRecentMatch previousMeeting, Integer points, Integer played,
                       Integer pointsToLeader, Integer relegationMargin, String zone, TeamNextMatch nextMatch) {
}
package com.matchforecast.backendv2.models.common.message;

import java.time.OffsetDateTime;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;

/**
 * V1'deki MatchSummary'nin kayıtta kullanılan alanları.
 *
 * @param id Maç (fixture) numarası
 * @param kickoff Başlama zamanı
 * @param league Lig
 * @param country Ülke
 * @param homeTeam Ev sahibi
 * @param awayTeam Deplasman
 */
@JsonIgnoreProperties(ignoreUnknown = true)
public record ForecastMatchInfo(Integer id, OffsetDateTime kickoff, String league, String country, String homeTeam, String awayTeam) {
}

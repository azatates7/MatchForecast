package com.matchforecast.backendv2.models.response.admin;

import java.time.OffsetDateTime;

/**
 * @param at Zaman
 * @param endpoint Uç nokta
 * @param query Sorgu
 * @param statusCode HTTP kodu
 * @param success Başarılı mı
 * @param error Hata
 * @param durationMs Süre
 * @param remaining İstekten sonra kalan kota
 */
public record ApiFootballRequestEntry(OffsetDateTime at, String endpoint, String query, int statusCode, boolean success, String error, int durationMs,
                                      Integer remaining) {
}

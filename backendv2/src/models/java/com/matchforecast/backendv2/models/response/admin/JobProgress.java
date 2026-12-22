package com.matchforecast.backendv2.models.response.admin;

import java.time.OffsetDateTime;

/**
 * Süren çalışmanın ilerlemesi; v1'deki DailyForecastProgressResponse (admin paneli birkaç saniyede bir okur).
 *
 * @param startedAt Başlangıç
 * @param force Elle yeniden üretim mi
 * @param triggeredBy Elle başlatan; zamanlanmış çalışmada null
 * @param total Hedef maç sayısı
 * @param done İşlenen maç sayısı
 * @param current İşlenen maç ("Ev – Deplasman"); henüz yoksa null
 */
public record JobProgress(OffsetDateTime startedAt, boolean force, String triggeredBy, int total, int done, String current) {
}

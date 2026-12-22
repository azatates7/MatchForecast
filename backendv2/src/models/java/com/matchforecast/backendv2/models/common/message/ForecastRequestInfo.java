package com.matchforecast.backendv2.models.common.message;

import java.time.OffsetDateTime;
import java.util.UUID;

/**
 * İşlem bilgisi (forecast_requests satırı); başlıklarda taşınır.
 *
 * @param uniqueId Üretimde verilen benzersiz kimlik (tekrar gelen mesaj ikinci satır oluşturmaz)
 * @param initiatedBy Başlatan (kullanıcı adı, "scheduler", "system"...)
 * @param requestedAt İstek zamanı
 * @param kind Generated / View / SecondHalf
 */
public record ForecastRequestInfo(UUID uniqueId, String initiatedBy, OffsetDateTime requestedAt, String kind) {
}

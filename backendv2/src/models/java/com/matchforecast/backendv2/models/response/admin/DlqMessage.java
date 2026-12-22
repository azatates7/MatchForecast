package com.matchforecast.backendv2.models.response.admin;

import java.time.OffsetDateTime;

/**
 * DLQ kaydı; v1'deki KafkaDlqMessageResponse.
 *
 * @param partition Her zaman 0
 * @param offset DLQ kimliği (dlq-id)
 * @param timestamp DLQ'ya yazıldığı an
 * @param fixtureId Maç numarası (fixture-id başlığı)
 * @param match "Ev – Deplasman"; gövde okunamazsa null
 * @param kickoff Başlama zamanı; gövde okunamazsa null
 * @param error Hata nedeni (error başlığı)
 * @param preview Gövde okunamazsa ilk 300 karakteri
 * @param replayedAt RabbitMQ'da her zaman null (yeniden işlenen kayıt silinir)
 */
public record DlqMessage(int partition, long offset, OffsetDateTime timestamp, int fixtureId, String match, OffsetDateTime kickoff, String error,
                         String preview, OffsetDateTime replayedAt) {
}

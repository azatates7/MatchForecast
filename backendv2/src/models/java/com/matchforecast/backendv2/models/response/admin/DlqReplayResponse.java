package com.matchforecast.backendv2.models.response.admin;

/**
 * @param replayed Yeniden gönderilen
 * @param skipped Atlanan (RabbitMQ'da her zaman 0)
 * @param failed Gönderilemeyen
 */
public record DlqReplayResponse(int replayed, int skipped, int failed) {
}

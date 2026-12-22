package com.matchforecast.backendv2.models.response.admin;

import java.util.List;

/**
 * DLQ özeti; v1'deki KafkaDlqReportResponse.
 *
 * @param enabled RabbitMQ açık mı
 * @param topic DLQ kuyruğunun adı
 * @param total DLQ'daki mesaj
 * @param pending Bekleyen (yeniden işlenen DLQ'dan silindiği için total ile aynı)
 * @param truncated Listede gösterilenden fazla mesaj var mı
 * @param messages Kayıtlar (en yeni önce)
 * @param broker "RabbitMQ"
 */
public record DlqReportResponse(boolean enabled, String topic, int total, int pending, boolean truncated, List<DlqMessage> messages, String broker) {
}

package com.matchforecast.backendv2.models.response.admin;

/**
 * @param broker "RabbitMQ"
 * @param destination Test mesajının yazıldığı kuyruk
 */
public record DlqTestResponse(String broker, String destination) {
}

package com.matchforecast.backendv2.models.response.auth;

/**
 * V1'deki PhoneRecoveryResponse.
 *
 * @param resetToken Tek kullanımlık şifre sıfırlama token'ı
 */
public record PhoneRecoveryResponse(String resetToken) {
}

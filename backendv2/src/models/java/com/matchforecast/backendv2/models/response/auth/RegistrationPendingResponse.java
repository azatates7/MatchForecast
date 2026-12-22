package com.matchforecast.backendv2.models.response.auth;

import java.time.OffsetDateTime;

/**
 * Kaydın 1. adımının sonucu; v1'deki RegistrationPendingResponse (202).
 *
 * @param email Kodun gönderildiği e-posta
 * @param expiresAt Kodun son geçerlilik anı
 * @param codeLength Kodun uzunluğu
 */
public record RegistrationPendingResponse(String email, OffsetDateTime expiresAt, int codeLength) {
}

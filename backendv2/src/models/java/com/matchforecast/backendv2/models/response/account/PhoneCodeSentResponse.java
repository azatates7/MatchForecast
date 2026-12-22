package com.matchforecast.backendv2.models.response.account;

import java.time.OffsetDateTime;

/**
 * @param hint Kodun gittiği numaranın maskeli hali
 * @param expiresAt Kodun son geçerlilik anı
 * @param codeLength Kod uzunluğu (6)
 */
public record PhoneCodeSentResponse(String hint, OffsetDateTime expiresAt, int codeLength) {
}

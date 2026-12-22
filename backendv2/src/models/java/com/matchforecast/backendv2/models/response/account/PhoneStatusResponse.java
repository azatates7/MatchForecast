package com.matchforecast.backendv2.models.response.account;

import java.time.OffsetDateTime;

/**
 * Kayıtlı numaranın maskeli hali ve bekleyen değişiklik; v1'deki PhoneStatusResponse.
 *
 * @param hint Doğrulanmış numaranın maskeli hali; yoksa null
 * @param verified Doğrulanmış numara var mı
 * @param pendingHint Kodu gönderilmiş, doğrulanmamış numara; yoksa null
 * @param pendingExpiresAt Bekleyen kodun son geçerlilik anı
 */
public record PhoneStatusResponse(String hint, boolean verified, String pendingHint, OffsetDateTime pendingExpiresAt) {
}

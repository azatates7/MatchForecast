package com.matchforecast.backendv2.models.request.account;

/**
 * V1'deki SubscriptionRequest.
 *
 * @param endpoint Push adresi
 * @param p256dh Tarayıcının açık anahtarı
 * @param auth Tarayıcının auth değeri
 * @param language Tarayıcı dili
 */
public record SubscriptionRequest(String endpoint, String p256dh, String auth, String language) {
}

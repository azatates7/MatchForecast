package com.matchforecast.backendv2.models.request.auth;

/**
 * V1'deki PhoneRecoveryRequest.
 *
 * @param email Hesabın e-postası
 * @param phone Hesaptaki doğrulanmış numara
 */
public record PhoneRecoveryRequest(String email, String phone) {
}

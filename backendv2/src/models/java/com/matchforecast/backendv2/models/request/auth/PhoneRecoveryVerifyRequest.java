package com.matchforecast.backendv2.models.request.auth;

/**
 * V1'deki PhoneRecoveryVerifyRequest.
 *
 * @param email Hesabın e-postası
 * @param code SMS ile gelen kod
 */
public record PhoneRecoveryVerifyRequest(String email, String code) {
}

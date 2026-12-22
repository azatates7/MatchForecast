package com.matchforecast.backendv2.models.request.auth;

/**
 * V1'deki VerifyRegistrationRequest.
 *
 * @param email E-posta
 * @param code E-postaya gönderilen 6 haneli kod
 */
public record VerifyRegistrationRequest(String email, String code) {
}

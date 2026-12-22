package com.matchforecast.backendv2.models.request.auth;

/**
 * V1'deki ForgotPasswordRequest.
 *
 * @param email E-posta
 */
public record ForgotPasswordRequest(String email) {
}

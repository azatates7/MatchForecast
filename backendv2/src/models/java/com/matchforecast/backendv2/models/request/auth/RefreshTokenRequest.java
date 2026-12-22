package com.matchforecast.backendv2.models.request.auth;

/**
 * V1'deki RefreshTokenRequest.
 *
 * @param refreshToken Ham refresh token
 */
public record RefreshTokenRequest(String refreshToken) {
}

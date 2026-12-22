package com.matchforecast.backendv2.models.request.auth;

/**
 * V1'deki TwoFactorLoginRequest.
 *
 * @param twoFactorToken Şifre adımının verdiği challenge token
 * @param code Authenticator kodu veya kurtarma kodu
 */
public record TwoFactorLoginRequest(String twoFactorToken, String code) {
}

package com.matchforecast.backendv2.models.response.account;

/**
 * @param enabled 2FA açık mı
 * @param recoveryCodesLeft Kalan kurtarma kodu
 */
public record TwoFactorStatusResponse(boolean enabled, int recoveryCodesLeft) {
}

package com.matchforecast.backendv2.models.response.account;

/**
 * @param secret Elle girmek için 4'erli gruplanmış Base32 secret
 * @param otpAuthUri QR içeriği
 * @param qrCodePng QR kodu (data:image/png;base64,...)
 */
public record TwoFactorSetupResponse(String secret, String otpAuthUri, String qrCodePng) {
}

package com.matchforecast.backendv2.models.response.account;

/**
 * @param password Üretilen şifre
 * @param length Uzunluğu
 */
public record PasswordResponse(String password, int length) {
}

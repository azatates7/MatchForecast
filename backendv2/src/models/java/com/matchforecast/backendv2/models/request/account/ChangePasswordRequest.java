package com.matchforecast.backendv2.models.request.account;

/**
 * V1'deki ChangePasswordRequest; alan adları aynı.
 *
 * @param currentPassword Mevcut şifre (şifresi olmayan hesapta boş)
 * @param newPassword Yeni şifre
 */
public record ChangePasswordRequest(String currentPassword, String newPassword) {
}

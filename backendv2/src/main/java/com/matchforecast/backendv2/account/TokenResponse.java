package com.matchforecast.backendv2.account;

import java.time.Instant;
import java.time.OffsetDateTime;
import java.time.ZoneId;

/**
 * V1'deki TokenResponse ile aynı alanlar (JSON: accessToken, tokenType, expiresAt, refreshToken, refreshTokenExpiresAt).
 * Zamanlar v1'deki gibi İstanbul saati ve ofsetiyle döner (ör. 2026-12-18T21:00:00+03:00).
 *
 * @param accessToken Access token
 * @param tokenType Her zaman "Bearer"
 * @param expiresAt Access token son geçerlilik anı
 * @param refreshToken Ham refresh token
 * @param refreshTokenExpiresAt Refresh token son geçerlilik anı
 */
public record TokenResponse(String accessToken, String tokenType, OffsetDateTime expiresAt, String refreshToken,
                            OffsetDateTime refreshTokenExpiresAt) {

    public static final ZoneId ISTANBUL = ZoneId.of("Europe/Istanbul");

    /**
     * @param accessToken Access token
     * @param expiresAt Access token son geçerlilik anı
     * @param refreshToken Ham refresh token
     * @param refreshTokenExpiresAt Refresh token son geçerlilik anı
     * @return Yanıt
     */
    public static TokenResponse of(String accessToken, Instant expiresAt, String refreshToken, Instant refreshTokenExpiresAt) {
        return new TokenResponse(accessToken, "Bearer", OffsetDateTime.ofInstant(expiresAt, ISTANBUL), refreshToken,
            OffsetDateTime.ofInstant(refreshTokenExpiresAt, ISTANBUL));
    }
}
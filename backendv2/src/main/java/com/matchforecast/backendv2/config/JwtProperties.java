package com.matchforecast.backendv2.config;

import org.springframework.boot.context.properties.ConfigurationProperties;

/**
 * V1 ile ortak JWT ayarları (matchforecast.jwt.*).
 * Değerler v1'in Jwt:* ayarlarıyla aynı olmalı; aksi halde v1 token'ı v2'de (ve tersi) reddedilir.
 *
 * @param secretKey HS256 imza anahtarı (UTF-8 olarak en az 32 byte)
 * @param issuer Beklenen / yazılan iss değeri
 * @param audience Beklenen / yazılan aud değeri
 * @param expiryMinutes Access token ömrü (dakika)
 * @param refreshTokenExpiryDays Refresh token ömrü (gün)
 */
@ConfigurationProperties("matchforecast.jwt")
public record JwtProperties(String secretKey, String issuer, String audience, int expiryMinutes, int refreshTokenExpiryDays) {
}
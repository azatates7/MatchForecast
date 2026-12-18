package com.matchforecast.backendv2.config;

import org.springframework.boot.context.properties.ConfigurationProperties;

/**
 * V1 ile ortak JWT ayarları (matchforecast.jwt.*).
 * Değerler v1'in Jwt:SecretKey, Jwt:Issuer ve Jwt:Audience ayarlarıyla aynı olmalı; aksi halde v1 token'ı v2'de reddedilir.
 *
 * @param secretKey HS256 imza anahtarı (UTF-8 olarak en az 32 byte)
 * @param issuer Beklenen iss değeri
 * @param audience Beklenen aud değeri
 */
@ConfigurationProperties("matchforecast.jwt")
public record JwtProperties(String secretKey, String issuer, String audience) {
}
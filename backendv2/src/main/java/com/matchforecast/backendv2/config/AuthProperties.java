package com.matchforecast.backendv2.config;

import org.springframework.boot.context.properties.ConfigurationProperties;

/**
 * V1 ile ortak giriş ayarları (matchforecast.auth.*), v1'deki Auth:* değerleri.
 * Art arda maxFailedLoginAttempts hatalı şifre => hesap lockoutMinutes boyunca kilitlenir; 0 = kapalı.
 *
 * @param maxFailedLoginAttempts Kilitlenmeden önceki hatalı deneme sayısı
 * @param lockoutMinutes Kilit süresi (dakika)
 */
@ConfigurationProperties("matchforecast.auth")
public record AuthProperties(int maxFailedLoginAttempts, int lockoutMinutes) {
}
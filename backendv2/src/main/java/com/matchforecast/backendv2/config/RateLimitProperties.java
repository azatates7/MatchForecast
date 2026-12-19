package com.matchforecast.backendv2.config;

import org.springframework.boot.context.properties.ConfigurationProperties;

/**
 * V1 ile ortak hız sınırı ayarları (matchforecast.rate-limiting.*), v1'deki RateLimiting:* değerleri.
 *
 * @param tokenPermitLimit Giriş / refresh: IP başına pencere içindeki en fazla istek
 * @param tokenWindowSeconds Pencere süresi (saniye)
 * @param trustCloudflareHeader İstemci IP'si CF-Connecting-IP başlığından okunsun mu; yalnızca API'ye sadece Cloudflare üzerinden erişilebiliyorsa (Cloudflare Tunnel) true olmalı, aksi halde istemci başlığı kendisi gönderip limiti atlatabilir
 * @param redisInstanceName V1'in Redis önekiyle aynı; sayaç anahtarı v1 ile ortak olsun diye
 */
@ConfigurationProperties("matchforecast.rate-limiting")
public record RateLimitProperties(int tokenPermitLimit, int tokenWindowSeconds, boolean trustCloudflareHeader, String redisInstanceName) {
}
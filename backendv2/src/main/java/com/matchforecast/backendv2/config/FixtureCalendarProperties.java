package com.matchforecast.backendv2.config;

import org.springframework.boot.context.properties.ConfigurationProperties;

/**
 * Haftalık fikstür dosyasının ayarları (matchforecast.fixture-calendar.*), v1'deki FixtureCalendar:* değerleri.
 *
 * @param enabled Fikstür yenilensin mi; v2'nin yenilemesi için ayrıca JobsV2__FixtureCalendar açılmalı
 * @param path Dosya yolu; göreli yol uygulamanın çalıştığı klasöre göredir. V1 ile aynı dosya gösterilebilir (biçim aynı)
 * @param daysAhead Bugünden sonraki kaç günün maçları alınır (gün başına bir API-Football isteği)
 * @param refreshDays Yenileme aralığı (gün)
 * @param minRemainingQuota Günün kalan API-Football hakkı bu sayıya inince durulur; canlı maçlara hak kalsın
 * @param delayMs İki istek arasındaki bekleme (ms)
 */
@ConfigurationProperties("matchforecast.fixture-calendar")
public record FixtureCalendarProperties(boolean enabled, String path, int daysAhead, int refreshDays, int minRemainingQuota, int delayMs) {

    /**
     * Değerler v1'deki gibi açılışta denetlenir.
     */
    public FixtureCalendarProperties {
        if (path == null || path.isBlank()) {
            throw new IllegalArgumentException("FixtureCalendar:Path boş olamaz.");
        }

        if (daysAhead < 2 || daysAhead > 120) {
            throw new IllegalArgumentException("FixtureCalendar:DaysAhead 2-120 arasında olmalı.");
        }

        if (delayMs < 0) {
            throw new IllegalArgumentException("FixtureCalendar:DelayMs negatif olamaz.");
        }
    }
}

package com.matchforecast.backendv2.jobs;

import java.time.Duration;

/**
 * Düzenli aralıkla çalışan arka plan işi (v1'deki BackgroundService'lerin karşılığı); açık olanları BackgroundTaskSchedules Quartz'a kaydeder.
 */
public interface BackgroundTask {

    /**
     * @return İşin adı (Quartz anahtarı ve log)
     */
    String name();

    /**
     * @return Ayarı açık ve gerekli bilgileri (anahtar vb.) dolu mu
     */
    boolean enabled();

    /**
     * @return Açılıştan ilk çalışmaya kadar geçen süre
     */
    Duration startDelay();

    /**
     * @return İki çalışma arasındaki süre
     */
    Duration interval();

    /**
     * Bir tur çalışır. Fırlatılan hata loglanır, sonraki turda yeniden denenir.
     */
    void runOnce();
}

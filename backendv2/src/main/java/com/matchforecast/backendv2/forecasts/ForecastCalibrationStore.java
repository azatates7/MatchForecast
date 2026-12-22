package com.matchforecast.backendv2.forecasts;

import java.time.Clock;
import java.time.Duration;
import java.time.Instant;

import com.matchforecast.backendv2.accuracy.AccuracyService;
import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.ForecastCalibration;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.stereotype.Component;

/**
 * Kalibrasyon tablosu; v1'deki ForecastCalibrationStore.
 * Son calibrationDays günün tahmin ve sonuçlarından calibrationRefreshHours'ta bir yeniden kurulur ve bellekte tutulur; yeniden başlatmada ilk tahminde kurulur.
 * Veritabanı hatasında kalibrasyonsuz devam edilir ve bir sonraki istekte yeniden denenir.
 */
@Component
public class ForecastCalibrationStore {

    private static final Log LOG = LogFactory.getLog(ForecastCalibrationStore.class);

    private final AccuracyService accuracy;
    private final ForecastProperties options;
    private final Clock clock;
    private ForecastCalibration current;
    private Instant builtAt;

    /**
     * @param accuracy Sonucu belli tahminler
     * @param options Kalibrasyon ayarları
     * @param clock Saat
     */
    public ForecastCalibrationStore(AccuracyService accuracy, ForecastProperties options, Clock clock) {
        this.accuracy = accuracy;
        this.options = options;
        this.clock = clock;
    }

    /**
     * Aynı anda tek istek kurar, diğerleri bekler.
     *
     * @return Geçerli kalibrasyon; kapalıysa ya da kurulamazsa boş
     */
    public synchronized ForecastCalibration get() {
        if (!options.calibration()) {
            return ForecastCalibration.EMPTY;
        }

        Instant now = clock.instant();
        if (current != null && now.isBefore(builtAt.plus(Duration.ofHours(Math.max(1, options.calibrationRefreshHours()))))) {
            return current;
        }

        try {
            current = ForecastCalibration.build(accuracy.settledPicks(Math.max(1, options.calibrationDays())), options);
            builtAt = now;
            LOG.info("Forecast calibration rebuilt: " + current.count() + " buckets adjusted.");

            return current;
        } catch (RuntimeException ex) {
            LOG.warn("Forecast calibration could not be built; forecasting without it.", ex);

            return ForecastCalibration.EMPTY;
        }
    }
}

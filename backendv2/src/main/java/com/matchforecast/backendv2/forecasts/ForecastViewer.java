package com.matchforecast.backendv2.forecasts;

import java.util.Map;

import com.matchforecast.backendv2.matches.MatchAccess;
import com.matchforecast.backendv2.security.V1JwtClaims;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.stereotype.Component;

/**
 * Kayıtlı tahmin herkes için ortaktır; kişiye göre alanlar burada çıkarılır (v1'deki ForViewer):
 * - market (bahis oranlarıyla karşılaştırma): misafir, forecast.market yetkisi yoksa görmez.
 * - secondHalf (ikinci yarı analizi): Forecast__SecondHalfOpenToAll kapalıyken forecast.second-half yetkisi gerekir.
 */
@Component
public class ForecastViewer {

    public static final String MARKET_PERMISSION = "forecast.market";
    public static final String SECOND_HALF_PERMISSION = "forecast.second-half";

    private final boolean secondHalfEnabled;
    private final boolean secondHalfOpenToAll;

    /**
     * @param secondHalfEnabled V1'deki Forecast:SecondHalf (ikinci yarı analizi açık / kapalı)
     * @param secondHalfOpenToAll V1'deki Forecast:SecondHalfOpenToAll
     */
    public ForecastViewer(@Value("${matchforecast.forecast.second-half:true}") boolean secondHalfEnabled,
                          @Value("${matchforecast.forecast.second-half-open-to-all:true}") boolean secondHalfOpenToAll) {
        this.secondHalfEnabled = secondHalfEnabled;
        this.secondHalfOpenToAll = secondHalfOpenToAll;
    }

    /**
     * @return İkinci yarı analizi açık mı
     */
    public boolean secondHalfEnabled() {
        return secondHalfEnabled;
    }

    /**
     * İkinci yarı analizini görebilir ve üretebilir mi: SecondHalfOpenToAll açıkken herkes, kapalıyken forecast.second-half yetkisi (ör. Pro grubu).
     *
     * @param jwt Görüntüleyenin token'ı
     * @return Görebiliyorsa true
     */
    public boolean canSeeSecondHalf(Jwt jwt) {
        return secondHalfOpenToAll || V1JwtClaims.hasPermission(jwt, SECOND_HALF_PERMISSION);
    }

    /**
     * Görüntüleyenin göremeyeceği alanları çıkarır (yerinde değiştirir).
     *
     * @param forecast Tahmin JSON'u
     * @param jwt Görüntüleyenin token'ı
     */
    public void filter(Map<String, Object> forecast, Jwt jwt) {
        if (forecast.get("market") != null && MatchAccess.isGuest(jwt) && !V1JwtClaims.hasPermission(jwt, MARKET_PERMISSION)) {
            forecast.put("market", null);
        }

        if (forecast.get("secondHalf") != null && !canSeeSecondHalf(jwt)) {
            forecast.put("secondHalf", null);
        }
    }
}
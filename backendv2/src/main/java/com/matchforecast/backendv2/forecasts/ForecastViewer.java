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

    private final boolean secondHalfOpenToAll;

    /**
     * @param secondHalfOpenToAll V1'deki Forecast:SecondHalfOpenToAll
     */
    public ForecastViewer(@Value("${matchforecast.forecast.second-half-open-to-all:true}") boolean secondHalfOpenToAll) {
        this.secondHalfOpenToAll = secondHalfOpenToAll;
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

        if (forecast.get("secondHalf") != null && !secondHalfOpenToAll && !V1JwtClaims.hasPermission(jwt, SECOND_HALF_PERMISSION)) {
            forecast.put("secondHalf", null);
        }
    }
}
package com.matchforecast.backendv2.matches;

import org.springframework.http.HttpStatus;

/**
 * API-Football'dan veri alınamadı; v1'deki ForecastException'ın API-Football kısmı.
 * Beklenen hatalar (plan kısıtı, kota) 4xx döner, böylece uygulama arızası gibi görünmez; diğerleri 502.
 */
public class ApiFootballException extends RuntimeException {

    private final HttpStatus status;

    /**
     * @param status Kullanıcıya dönecek HTTP durumu
     * @param message Kullanıcıya gösterilecek metin (istek dilinde)
     */
    public ApiFootballException(HttpStatus status, String message) {
        super(message);
        this.status = status;
    }

    /**
     * @return Kullanıcıya dönecek HTTP durumu
     */
    public HttpStatus getStatus() {
        return status;
    }
}
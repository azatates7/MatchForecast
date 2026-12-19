package com.matchforecast.backendv2.forecasts.engine;

import org.springframework.http.HttpStatus;

/**
 * Tahmin üretilemedi (beklenen durum: AI cevabı okunamadı, maç yok vb.); mesaj kullanıcıya gösterilir. V1'deki ForecastException.
 */
public class ForecastException extends RuntimeException {

    private final HttpStatus status;

    /**
     * @param status Kullanıcıya dönecek HTTP durumu
     * @param message Kullanıcıya gösterilecek metin (istek dilinde)
     */
    public ForecastException(HttpStatus status, String message) {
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
package com.matchforecast.backendv2.sms;

/**
 * SMS gönderimi (kurtarma telefonu kodları); v1'deki ISmsSender.
 */
public interface SmsSender {

    /**
     * @param phone E.164 biçiminde numara (ör. +905321234567)
     * @param message Mesaj metni
     * @throws IllegalStateException Gönderim kapalıysa ya da sağlayıcı reddederse
     */
    void send(String phone, String message);
}
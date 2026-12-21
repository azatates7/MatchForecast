package com.matchforecast.backendv2.admin;

import org.springframework.http.HttpStatus;

/**
 * Yönetim işleminin sonucu: başarılıysa status null; değilse kullanıcıya gösterilecek hata (v1'deki Problem cevabı).
 *
 * @param status Hata kodu; başarılıysa null
 * @param error Hata metni; başarılıysa null
 */
public record AdminResult(HttpStatus status, String error) {

    private static final AdminResult OK = new AdminResult(null, null);

    /**
     * @return Başarılı
     */
    public static AdminResult ok() {
        return OK;
    }

    /**
     * @return Kayıt bulunamadı (404, gövdesiz)
     */
    public static AdminResult notFound() {
        return new AdminResult(HttpStatus.NOT_FOUND, null);
    }

    /**
     * @param error Hata metni
     * @return Geçersiz istek (400)
     */
    public static AdminResult badRequest(String error) {
        return new AdminResult(HttpStatus.BAD_REQUEST, error);
    }

    /**
     * @param error Hata metni
     * @return Çakışma (409)
     */
    public static AdminResult conflict(String error) {
        return new AdminResult(HttpStatus.CONFLICT, error);
    }

    /**
     * @return Başarılıysa true
     */
    public boolean succeeded() {
        return status == null;
    }
}
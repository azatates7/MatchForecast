package com.matchforecast.backendv2.ai;

import com.matchforecast.backendv2.web.Lang;
import org.springframework.http.HttpStatus;

/**
 * AI çağrısı yapılamadı; mesaj kullanıcıya gösterilir (istek dilinde).
 * Sağlayıcının ham cevabı ve anahtar bilgisi mesaja konmaz; ayrıntı yalnızca loglanır.
 * UpstreamStatus, ai_usages.status_code'a sağlayıcının gerçek kodunu (ör. 429) yazmak içindir; kullanıcıya dönen kod farklı olabilir (429 => 503).
 */
public class AiException extends RuntimeException {

    private final HttpStatus status;
    private final Integer upstreamStatus;

    /**
     * @param status Kullanıcıya dönecek HTTP durumu
     * @param message Kullanıcıya gösterilecek metin
     * @param upstreamStatus Sağlayıcının döndürdüğü HTTP durumu; yoksa null
     */
    public AiException(HttpStatus status, String message, Integer upstreamStatus) {
        super(message);
        this.status = status;
        this.upstreamStatus = upstreamStatus;
    }

    /**
     * Sağlayıcı başarısız HTTP durumu döndürdü; v1'deki AiUpstreamError ile aynı mesajlar.
     *
     * @param provider Sağlayıcı adı
     * @param upstream Sağlayıcının HTTP durumu
     * @return Hata
     */
    public static AiException upstream(String provider, int upstream) {
        if (upstream == 429) {
            return new AiException(HttpStatus.SERVICE_UNAVAILABLE, Lang.t(
                "AI servisinin istek kotası şu an dolu. Birkaç dakika sonra tekrar deneyin.",
                "The AI service's request quota is currently exhausted. Please try again in a few minutes."), upstream);
        } else if (upstream == 500 || upstream == 502 || upstream == 503 || upstream == 504) {
            return new AiException(HttpStatus.SERVICE_UNAVAILABLE, Lang.t(
                "AI servisi şu an yoğun. Birkaç dakika sonra tekrar deneyin.",
                "The AI service is busy right now. Please try again in a few minutes."), upstream);
        } else if (upstream == 401 || upstream == 403) {
            return new AiException(HttpStatus.BAD_GATEWAY, Lang.t(
                "AI servisi (" + provider + ") isteği reddetti: anahtar veya yetki sorunu. Ayrıntı sunucu loglarında.",
                "The AI service (" + provider + ") rejected the request: key or permission problem. See the server logs for details."), upstream);
        }

        return new AiException(HttpStatus.BAD_GATEWAY, Lang.t(
            "AI servisi (" + provider + ") isteği işleyemedi (HTTP " + upstream + "). Ayrıntı sunucu loglarında.",
            "The AI service (" + provider + ") could not process the request (HTTP " + upstream + "). See the server logs for details."), upstream);
    }

    /**
     * @return Kullanıcıya dönecek HTTP durumu
     */
    public HttpStatus getStatus() {
        return status;
    }

    /**
     * @return Sağlayıcının HTTP durumu; yoksa null
     */
    public Integer getUpstreamStatus() {
        return upstreamStatus;
    }
}
package com.matchforecast.backendv2.web;

import com.matchforecast.backendv2.admin.AdminResult;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * Yönetim uçlarının (roller, gruplar, yetkiler) ortak cevapları ve alan kuralları; v1'deki doğrulama mesajlarıyla aynı anlamda.
 */
final class AdminResponses {

    private AdminResponses() {
    }

    /**
     * @param result Servis sonucu
     * @return Başarılıysa 204; değilse hata (404 gövdesiz, diğerleri ProblemDetail)
     */
    static ResponseEntity<?> toResponse(AdminResult result) {
        if (result.succeeded()) {
            return ResponseEntity.noContent().build();
        }

        return result.error() == null ? ResponseEntity.status(result.status()).build() : problem(result.status(), result.error());
    }

    /**
     * @return 403
     */
    static ResponseEntity<?> forbidden() {
        return problem(HttpStatus.FORBIDDEN, Lang.t("Bu işlem için yetkiniz yok.", "You do not have permission for this action."));
    }

    /**
     * @param status Kod
     * @param detail Mesaj
     * @return ProblemDetail cevabı
     */
    static ResponseEntity<ProblemDetail> problem(HttpStatus status, String detail) {
        return ResponseEntity.status(status).body(ProblemDetail.forStatusAndDetail(status, detail));
    }

    /**
     * @param jwt Token
     * @return İsteği yapan kullanıcının id'si; okunamazsa null
     */
    static Integer currentUserId(Jwt jwt) {
        try {
            return Integer.valueOf(jwt.getSubject());
        } catch (NumberFormatException ex) {
            return null;
        }
    }

    /**
     * Zorunlu metin alanı (v1'deki [Required, MaxLength]): boş ya da yalnızca boşluk olamaz.
     *
     * @param value Değer
     * @param max En fazla karakter
     * @param labelTr Alan adı (Türkçe)
     * @param labelEn Alan adı (İngilizce)
     * @return Hata metni; geçerliyse null
     */
    static String required(String value, int max, String labelTr, String labelEn) {
        if (value == null || value.isBlank()) {
            return Lang.t(labelTr + " gerekli.", labelEn + " is required.");
        }

        return optional(value, max, labelTr, labelEn);
    }

    /**
     * İsteğe bağlı metin alanı (v1'deki [MaxLength]).
     *
     * @param value Değer; null olabilir
     * @param max En fazla karakter
     * @param labelTr Alan adı (Türkçe)
     * @param labelEn Alan adı (İngilizce)
     * @return Hata metni; geçerliyse null
     */
    static String optional(String value, int max, String labelTr, String labelEn) {
        if (value != null && value.length() > max) {
            return Lang.t(labelTr + " en fazla " + max + " karakter olabilir.", labelEn + " can be at most " + max + " characters.");
        }

        return null;
    }

    /**
     * @param errors Kontrol sonuçları (sırayla)
     * @return İlk hata; hepsi geçerliyse null
     */
    static String first(String... errors) {
        for (String error : errors) {
            if (error != null) {
                return error;
            }
        }

        return null;
    }
}
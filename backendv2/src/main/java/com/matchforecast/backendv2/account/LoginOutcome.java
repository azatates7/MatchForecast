package com.matchforecast.backendv2.account;

import java.time.Instant;

/**
 * Giriş sonucu; v1'deki LoginOutcome ile aynı durumlar.
 * Token (giriş tamam), LockedUntil (hesap kilitli), DeletedUserName / DeletedEmail (hesap silinmiş), TwoFactorRequired (2FA adımı v1'de) veya hiçbiri (başarısız; sebep dışarı sızdırılmaz).
 *
 * @param token Token yanıtı
 * @param lockedUntil Kilidin bittiği an
 * @param deletedUserName Silinmiş hesabın kullanıcı adı
 * @param deletedEmail Silinmiş hesabın e-postası
 * @param twoFactorRequired İki adımlı doğrulama gerekli
 */
public record LoginOutcome(TokenResponse token, Instant lockedUntil, String deletedUserName, String deletedEmail, boolean twoFactorRequired) {

    /**
     * @return Başarısız giriş
     */
    public static LoginOutcome failed() {
        return new LoginOutcome(null, null, null, null, false);
    }

    /**
     * @param token Token yanıtı
     * @return Başarılı giriş
     */
    public static LoginOutcome success(TokenResponse token) {
        return new LoginOutcome(token, null, null, null, false);
    }

    /**
     * @param until Kilidin bittiği an
     * @return Kilitli hesap
     */
    public static LoginOutcome locked(Instant until) {
        return new LoginOutcome(null, until, null, null, false);
    }

    /**
     * @param userName Kullanıcı adı
     * @param email E-posta
     * @return Silinmiş hesap
     */
    public static LoginOutcome deleted(String userName, String email) {
        return new LoginOutcome(null, null, userName, email, false);
    }

    /**
     * @return 2FA gerekli
     */
    public static LoginOutcome needsTwoFactor() {
        return new LoginOutcome(null, null, null, null, true);
    }
}
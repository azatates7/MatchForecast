package com.matchforecast.backendv2.account;

import java.time.Instant;

import com.matchforecast.backendv2.models.response.auth.TokenResponse;
import com.matchforecast.backendv2.models.response.auth.TwoFactorChallengeResponse;

/**
 * Giriş sonucu; v1'deki LoginOutcome ile aynı durumlar.
 * Token (giriş tamam), Challenge (2FA kodu gerekli), LockedUntil (hesap kilitli), DeletedUserName / DeletedEmail (hesap silinmiş) veya hiçbiri (başarısız; sebep dışarı sızdırılmaz).
 *
 * @param token Token yanıtı
 * @param lockedUntil Kilidin bittiği an
 * @param deletedUserName Silinmiş hesabın kullanıcı adı
 * @param deletedEmail Silinmiş hesabın e-postası
 * @param challenge İki adımlı doğrulama gerekli: kod POST /api/v2/auth/2fa ile bu token'la gönderilir
 */
public record LoginOutcome(TokenResponse token, Instant lockedUntil, String deletedUserName, String deletedEmail, TwoFactorChallengeResponse challenge) {

    /**
     * @return Başarısız giriş
     */
    public static LoginOutcome failed() {
        return new LoginOutcome(null, null, null, null, null);
    }

    /**
     * @param token Token yanıtı
     * @return Başarılı giriş
     */
    public static LoginOutcome success(TokenResponse token) {
        return new LoginOutcome(token, null, null, null, null);
    }

    /**
     * @param until Kilidin bittiği an
     * @return Kilitli hesap
     */
    public static LoginOutcome locked(Instant until) {
        return new LoginOutcome(null, until, null, null, null);
    }

    /**
     * @param userName Kullanıcı adı
     * @param email E-posta
     * @return Silinmiş hesap
     */
    public static LoginOutcome deleted(String userName, String email) {
        return new LoginOutcome(null, null, userName, email, null);
    }

    /**
     * @param challenge İmzalı challenge
     * @return 2FA kodu gerekli
     */
    public static LoginOutcome twoFactor(TwoFactorChallengeResponse challenge) {
        return new LoginOutcome(null, null, null, null, challenge);
    }
}
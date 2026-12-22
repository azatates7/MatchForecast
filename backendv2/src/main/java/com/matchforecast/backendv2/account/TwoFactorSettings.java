package com.matchforecast.backendv2.account;

import java.time.Clock;
import java.util.List;

import com.matchforecast.backendv2.web.Lang;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

/**
 * Giriş yapmış kullanıcının kendi iki adımlı doğrulaması (yönetim paneli => Güvenlik); v1'deki TwoFactorController ile aynı kurallar.
 * Akış: setup (QR + secret) => authenticator'daki kodla enable (kurtarma kodları bir kez gösterilir) => girişte kod istenir.
 * Kapatmak ve kurtarma kodlarını yenilemek geçerli bir kod (veya kurtarma kodu) ister: açık kalmış bir oturumu ele geçiren biri 2FA'yı kendiliğinden kapatamasın.
 * Admin için 2FA zorunlu; kapatılamaz (telefonu kaybeden Admin'in 2FA'sını başka bir yönetici v1'den sıfırlar).
 */
@Service
public class TwoFactorSettings {

    /**
     * İşlem sonucu: başarılıysa yanıt gövdesi (gövdesiz başarıda null), değilse HTTP durumu ve kullanıcıya gösterilecek metin.
     *
     * @param body Yanıt gövdesi
     * @param status Hata durumu; başarılıysa null
     * @param error Hata metni; başarılıysa null
     */
    public record Outcome(Object body, HttpStatus status, String error) {

        static Outcome ok(Object body) {
            return new Outcome(body, null, null);
        }

        static Outcome fail(HttpStatus status, String error) {
            return new Outcome(null, status, error);
        }
    }

    /**
     * @param recoveryCodes Kurtarma kodları (düz halleri yalnızca bu yanıtta görülür)
     */
    public record RecoveryCodes(List<String> recoveryCodes) {
    }

    private final UserAccountRepository users;
    private final TwoFactorService twoFactor;
    private final AccessResolver access;
    private final Clock clock;

    /**
     * @param users Kullanıcı deposu
     * @param twoFactor İki adımlı doğrulama
     * @param access Rol çözücü (Admin kontrolü)
     * @param clock Saat
     */
    public TwoFactorSettings(UserAccountRepository users, TwoFactorService twoFactor, AccessResolver access, Clock clock) {
        this.users = users;
        this.twoFactor = twoFactor;
        this.access = access;
        this.clock = clock;
    }

    /**
     * @param userId Kullanıcı
     * @return Durum (enabled, recoveryCodesLeft)
     */
    @Transactional(readOnly = true)
    public Outcome status(int userId) {
        UserAccount user = find(userId);

        return user == null ? notFound() : Outcome.ok(TwoFactorService.status(user));
    }

    /**
     * Yeni secret ve QR; 2FA zaten açıksa 409.
     *
     * @param userId Kullanıcı
     * @return Secret, otpauth adresi ve QR
     */
    @Transactional
    public Outcome setup(int userId) {
        UserAccount user = find(userId);
        if (user == null) {
            return notFound();
        } else if (user.isTwoFactorEnabled()) {
            return Outcome.fail(HttpStatus.CONFLICT, Lang.t(
                "İki adımlı doğrulama zaten açık. Yeniden kurmak için önce kapatın.", "Two-factor authentication is already on. Turn it off first to set it up again.",
                "Die Zwei-Faktor-Authentifizierung ist bereits aktiv. Schalte sie zuerst aus, um sie neu einzurichten."));
        }

        return Outcome.ok(twoFactor.setup(user));
    }

    /**
     * Kurulumu authenticator koduyla onaylar.
     *
     * @param userId Kullanıcı
     * @param code Kod
     * @return Kurtarma kodları
     */
    @Transactional
    public Outcome enable(int userId, String code) {
        UserAccount user = find(userId);
        if (user == null) {
            return notFound();
        }

        List<String> codes = twoFactor.enable(user, code, clock.instant());

        return codes == null ? invalidCode() : Outcome.ok(new RecoveryCodes(codes));
    }

    /**
     * 2FA'yı kapatır; Admin'de kapatılamaz.
     *
     * @param userId Kullanıcı
     * @param code Authenticator kodu veya kurtarma kodu
     * @return Gövdesiz başarı ya da hata
     */
    @Transactional
    public Outcome disable(int userId, String code) {
        UserAccount user = find(userId);
        if (user == null) {
            return notFound();
        } else if (access.roles(userId).contains(AccessResolver.ADMIN_ROLE)) {
            return Outcome.fail(HttpStatus.BAD_REQUEST, Lang.t(
                "Yönetici hesaplarında iki adımlı doğrulama zorunludur; kapatılamaz.",
                "Two-step verification is mandatory for admin accounts and cannot be turned off.",
                "Für Administratorkonten ist die Zwei-Faktor-Authentifizierung Pflicht und kann nicht ausgeschaltet werden."));
        }

        if (!twoFactor.verifyCode(user, code, clock.instant(), true)) {
            return invalidCode();
        }

        TwoFactorService.disable(user);
        user.setUpdatedAt(clock.instant());

        return Outcome.ok(null);
    }

    /**
     * Yeni kurtarma kodları (eskiler geçersiz olur).
     *
     * @param userId Kullanıcı
     * @param code Authenticator kodu veya kurtarma kodu
     * @return Kurtarma kodları
     */
    @Transactional
    public Outcome regenerateRecoveryCodes(int userId, String code) {
        UserAccount user = find(userId);
        if (user == null) {
            return notFound();
        } else if (!twoFactor.verifyCode(user, code, clock.instant(), true)) {
            return invalidCode();
        }

        return Outcome.ok(new RecoveryCodes(TwoFactorService.newRecoveryCodes(user)));
    }

    private UserAccount find(int userId) {
        return users.findById(userId).filter(user -> !user.isDeleted()).orElse(null);
    }

    private static Outcome notFound() {
        return Outcome.fail(HttpStatus.NOT_FOUND, Lang.t("Hesap bulunamadı.", "Account not found.", "Konto nicht gefunden."));
    }

    private static Outcome invalidCode() {
        return Outcome.fail(HttpStatus.BAD_REQUEST, Lang.t(
            "Doğrulama kodu hatalı. Authenticator uygulamasındaki güncel 6 haneli kodu girin.",
            "The verification code is incorrect. Enter the current 6-digit code from your authenticator app.",
            "Der Bestätigungscode ist falsch. Gib den aktuellen 6-stelligen Code aus deiner Authenticator-App ein."));
    }
}
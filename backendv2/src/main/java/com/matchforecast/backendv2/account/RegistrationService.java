package com.matchforecast.backendv2.account;

import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.time.Clock;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.List;
import java.util.Locale;
import java.util.Optional;

import com.matchforecast.backendv2.mail.MailService;
import com.matchforecast.backendv2.security.IdentityPasswordHasher;
import com.matchforecast.backendv2.web.Lang;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.dao.DataAccessException;
import org.springframework.dao.DuplicateKeyException;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;
import org.springframework.transaction.support.TransactionTemplate;
import org.springframework.web.util.HtmlUtils;

/**
 * İki adımlı kayıt; v1'deki StartRegistrationAsync / CompleteRegistrationAsync ile aynı kurallar ve aynı tablo (pending_registrations).
 * 1) start: bilgiler kontrol edilir (kullanıcı adı / e-posta boşta mı, geçici e-posta servisi mi), şifre hash'lenir ve 6 haneli kodun hash'iyle birlikte Auth__RegistrationCodeMinutes (3) dakikalığına yazılır; kod e-postayla gönderilir. Aynı e-postayla yeniden başlatmak yeni kod üretir.
 * 2) complete: kod doğruysa kullanıcı "User" rolüyle ve e-postası doğrulanmış olarak açılır, giriş yapılır. E-posta silinmiş bir hesaba aitse o hesap geri açılır.
 * Süre dolmuşsa ya da 5 yanlış denemeden sonra bekleyen kayıt silinir; kayıt baştan yapılır.
 * V1 ile aynı tablo kullanıldığı için v1'de başlatılan kayıt v2'de tamamlanabilir (ve tersi).
 * Kullanıcı satırı JDBC ile yazılır: UserAccount yalnızca girişin kullandığı kolonları eşler, yeni satır ve geri açma tüm kolonlara dokunur.
 */
@Service
public class RegistrationService {

    public static final int MAX_ATTEMPTS = 5;
    public static final int CODE_LENGTH = 6;

    private static final Log LOG = LogFactory.getLog(RegistrationService.class);
    private static final SecureRandom RANDOM = new SecureRandom();

    private static final String TAKEN_USER_NAME = """
        SELECT EXISTS (SELECT 1 FROM matchforecast.users WHERE user_name = :userName AND NOT (is_deleted AND email = :email))
        """;
    private static final String TAKEN_EMAIL = """
        SELECT EXISTS (SELECT 1 FROM matchforecast.users WHERE email = :email AND NOT is_deleted)
        """;
    private static final String UPSERT_PENDING = """
        INSERT INTO matchforecast.pending_registrations
            (email, user_name, display_name, password_hash, code_hash, attempts, created_at, expires_at)
        VALUES (:email, :userName, :displayName, :passwordHash, :codeHash, 0, :createdAt, :expiresAt)
        ON CONFLICT (email) DO UPDATE SET user_name = EXCLUDED.user_name, display_name = EXCLUDED.display_name,
            password_hash = EXCLUDED.password_hash, code_hash = EXCLUDED.code_hash, attempts = 0,
            created_at = EXCLUDED.created_at, expires_at = EXCLUDED.expires_at
        """;
    // Google girişi de yeni kullanıcıyı aynı sorgularla açar (GoogleLoginService).
    static final String INSERT_USER = """
        INSERT INTO matchforecast.users
            (user_name, email, display_name, password_hash, email_confirmed, two_factor_enabled, is_active, is_deleted,
             failed_login_count, kickoff_notifications_off, lineup_notifications_off, last_login_at)
        VALUES (:userName, :email, :displayName, :passwordHash, TRUE, FALSE, TRUE, FALSE, 0, FALSE, FALSE, :now)
        RETURNING id
        """;
    static final String ADD_DEFAULT_ROLE = """
        INSERT INTO matchforecast.user_roles (user_id, role_id, created_at, created_by, status, is_deleted)
        SELECT :userId, id, :now, 'System', 0, FALSE FROM matchforecast.roles WHERE name = 'User'
        ON CONFLICT DO NOTHING
        """;
    // Silmede hesaba bağlı her şey temizlendiği için hesap yepyeni gibi açılır; first_created_at değişmez.
    private static final String REACTIVATE = """
        UPDATE matchforecast.users SET user_name = :userName, display_name = :displayName, password_hash = :passwordHash,
            email_confirmed = TRUE, is_deleted = FALSE, deleted_at = NULL, created_at = :now, updated_at = :now, last_login_at = :now,
            failed_login_count = 0, lockout_end_at = NULL, two_factor_enabled = FALSE, two_factor_secret = NULL,
            two_factor_recovery_codes = NULL, two_factor_last_used_step = NULL
        WHERE id = :id
        """;

    private final JdbcClient jdbc;
    private final TransactionTemplate transactions;
    private final IdentityPasswordHasher hasher = new IdentityPasswordHasher();
    private final AuthService auth;
    private final MailService mail;
    private final Clock clock;
    private final int codeMinutes;
    private final String siteUrl;

    /**
     * Kaydın 1. adımının sonucu; v1'deki RegistrationPendingResponse (202).
     *
     * @param email Kodun gönderildiği e-posta
     * @param expiresAt Kodun son geçerlilik anı
     * @param codeLength Kodun uzunluğu
     */
    public record Pending(String email, OffsetDateTime expiresAt, int codeLength) {
    }

    /**
     * 1. Adımın sonucu: başarılıysa pending, değilse hata metni (conflict: ad / e-posta alınmış => 409).
     *
     * @param pending Bekleyen kayıt
     * @param error Hata metni
     * @param conflict Ad / e-posta alınmışsa true
     */
    public record StartResult(Pending pending, String error, boolean conflict) {
    }

    /**
     * 2. Adımın sonucu: başarılıysa token'lar, değilse hata metni.
     *
     * @param token Token'lar
     * @param error Hata metni
     */
    public record CompleteResult(TokenResponse token, String error) {
    }

    private record PendingRow(String email, String userName, String displayName, String passwordHash, String codeHash, int attempts,
                              OffsetDateTime expiresAt) {
    }

    private record DeletedAccount(int id, boolean active) {
    }

    /**
     * @param jdbc JDBC istemcisi
     * @param transactions İşlem şablonu (kullanıcı ve rolü birlikte yazılır)
     * @param auth Giriş (token üretimi)
     * @param mail E-posta
     * @param clock Saat
     * @param codeMinutes Kodun geçerlilik süresi (v1'deki Auth:RegistrationCodeMinutes)
     * @param siteUrl Hoş geldin e-postasındaki site adresi (v1'de şifre sıfırlama adresiyle aynı)
     */
    public RegistrationService(JdbcClient jdbc, TransactionTemplate transactions, AuthService auth, MailService mail, Clock clock,
                               @Value("${matchforecast.auth.registration-code-minutes:3}") int codeMinutes,
                               @Value("${matchforecast.auth.password-reset-url:http://localhost:4200/}") String siteUrl) {
        this.jdbc = jdbc;
        this.transactions = transactions;
        this.auth = auth;
        this.mail = mail;
        this.clock = clock;
        this.codeMinutes = Math.max(1, codeMinutes);
        this.siteUrl = siteUrl;
    }

    /**
     * Kaydın 1. adımı: kod e-postası beklenerek gönderilir; gönderilemezse kullanıcı hemen hata görür (kodsuz bekleyip süresini doldurmaz).
     *
     * @param userNameInput Kullanıcı adı
     * @param emailInput E-posta
     * @param password Şifre
     * @param displayNameInput Görünen ad (isteğe bağlı)
     * @return Bekleyen kayıt ya da hata
     */
    public StartResult start(String userNameInput, String emailInput, String password, String displayNameInput) {
        String userName = userNameInput.strip().toLowerCase(Locale.ROOT);
        String email = emailInput.strip().toLowerCase(Locale.ROOT);
        if (DisposableEmailDomains.isDisposable(email)) {
            return new StartResult(null, Lang.t("Geçici e-posta adresleriyle kayıt olunamaz; kalıcı bir adres kullanın.",
                "Disposable e-mail addresses cannot be used; please use a permanent address.",
                "Wegwerf-E-Mail-Adressen sind nicht erlaubt; bitte verwende eine dauerhafte Adresse."), false);
        }

        String taken = takenError(userName, email);
        if (taken != null) {
            return new StartResult(null, taken, true);
        }

        String code = String.format(Locale.ROOT, "%06d", RANDOM.nextInt(1_000_000));
        OffsetDateTime now = OffsetDateTime.now(clock.withZone(ZoneOffset.UTC));
        OffsetDateTime expiresAt = now.plusMinutes(codeMinutes);
        String displayName = displayNameInput == null || displayNameInput.isBlank() ? null : displayNameInput.strip();
        try {
            jdbc.sql(UPSERT_PENDING)
                .param("email", email)
                .param("userName", userName)
                .param("displayName", displayName)
                .param("passwordHash", hasher.hash(password))
                .param("codeHash", AuthService.hash(code))
                .param("createdAt", now)
                .param("expiresAt", expiresAt)
                .update();
        } catch (DataAccessException ex) {
            LOG.warn("Pending registration could not be saved. UserName: " + userName, ex);

            return new StartResult(null, Lang.t("Kayıt şu an yapılamıyor; biraz sonra tekrar deneyin.",
                "Sign-up is unavailable right now; please try again later.",
                "Die Registrierung ist gerade nicht möglich; bitte versuche es später erneut."), false);
        }

        String name = HtmlUtils.htmlEscape(displayName != null ? displayName : userName);
        String subject = Lang.t("Maç Analiz doğrulama kodu: " + code, "Match Forecast verification code: " + code, "Spielanalyse Bestätigungscode: " + code);
        String codeLine = "<p style=\"font-size:24px;font-weight:700;letter-spacing:4px\">" + code + "</p>\n";
        String body = Lang.t(
            "<p>Merhaba " + name + ",</p>\n<p>Maç Analiz doğrulama kodun:</p>\n" + codeLine
                + "<p>Kod " + codeMinutes + " dakika geçerlidir. Kayıt olmaya çalışan sen değilsen bu e-postayı yok sayabilirsin; hesap açılmaz.</p>",
            "<p>Hello " + name + ",</p>\n<p>Your Match Forecast verification code is:</p>\n" + codeLine
                + "<p>The code is valid for " + codeMinutes + " minutes. If you did not try to sign up, you can ignore this e-mail; no account will be created.</p>",
            "<p>Hallo " + name + ",</p>\n<p>dein Spielanalyse-Bestätigungscode lautet:</p>\n" + codeLine
                + "<p>Der Code ist " + codeMinutes + " Minuten gültig. Wenn du dich nicht registrieren wolltest, kannst du diese E-Mail ignorieren; "
                + "es wird kein Konto erstellt.</p>");
        try {
            mail.send(List.of(email), subject, body);
        } catch (RuntimeException ex) {
            LOG.error("Registration verification e-mail could not be sent. UserName: " + userName, ex);
            deletePending(email);

            return new StartResult(null, Lang.t("Doğrulama e-postası gönderilemedi; e-posta adresini kontrol edip tekrar deneyin.",
                "The verification e-mail could not be sent; check the address and try again.",
                "Die Bestätigungs-E-Mail konnte nicht gesendet werden; prüfe die Adresse und versuche es erneut."), false);
        }

        return new StartResult(new Pending(email, expiresAt.atZoneSameInstant(TokenResponse.ISTANBUL).toOffsetDateTime(), CODE_LENGTH), null,
            false);
    }

    /**
     * Kaydın 2. adımı: kod doğruysa hesabı açar ya da silinmiş hesabı geri açar ve giriş yapar.
     *
     * @param emailInput E-posta
     * @param codeInput Kod (rakam dışı karakterler atılır)
     * @return Token'lar ya da hata
     */
    public CompleteResult complete(String emailInput, String codeInput) {
        String email = emailInput.strip().toLowerCase(Locale.ROOT);
        OffsetDateTime now = OffsetDateTime.now(clock.withZone(ZoneOffset.UTC));
        PendingRow pending = findPending(email).orElse(null);
        if (pending == null || !pending.expiresAt().isAfter(now)) {
            return new CompleteResult(null, Lang.t("Kodun süresi doldu ya da kayıt bulunamadı. Kayıt formunu yeniden gönderin.",
                "The code has expired or the sign-up was not found. Please submit the sign-up form again.",
                "Der Code ist abgelaufen oder die Registrierung wurde nicht gefunden. Bitte sende das Formular erneut ab."));
        }

        String code = codeInput.replaceAll("[^0-9]", "");
        if (!MessageDigest.isEqual(AuthService.hash(code).getBytes(StandardCharsets.US_ASCII),
            pending.codeHash().getBytes(StandardCharsets.US_ASCII))) {
            int attempts = pending.attempts() + 1;
            if (attempts >= MAX_ATTEMPTS) {
                deletePending(email);

                return new CompleteResult(null, Lang.t("Çok fazla hatalı deneme. Kayıt formunu yeniden gönderin.",
                    "Too many wrong attempts. Please submit the sign-up form again.",
                    "Zu viele Fehlversuche. Bitte sende das Registrierungsformular erneut ab."));
            }

            jdbc.sql("UPDATE matchforecast.pending_registrations SET attempts = :attempts WHERE email = :email")
                .param("attempts", attempts)
                .param("email", email)
                .update();
            int left = MAX_ATTEMPTS - attempts;

            return new CompleteResult(null, Lang.t("Kod hatalı. Kalan deneme: " + left + ".", "Wrong code. Attempts left: " + left + ".",
                "Falscher Code. Verbleibende Versuche: " + left + "."));
        }

        // Kod bir kez kullanılır; aynı kodla ikinci istek (çift tıklama) kayıt bulunamadı hatası alır.
        deletePending(email);

        // Kod gönderildikten sonra aynı ad / e-postayla başka biri kaydolmuş olabilir.
        String taken = takenError(pending.userName(), pending.email());
        if (taken != null) {
            return new CompleteResult(null, taken);
        }

        DeletedAccount deleted = jdbc.sql("SELECT id, is_active FROM matchforecast.users WHERE email = :email AND is_deleted LIMIT 1")
            .param("email", pending.email())
            .query((rs, row) -> new DeletedAccount(rs.getInt("id"), rs.getBoolean("is_active")))
            .optional()
            .orElse(null);
        int userId;
        try {
            if (deleted != null) {
                if (!deleted.active()) {
                    return new CompleteResult(null, Lang.t("Bu hesap yönetici tarafından kapatılmış.",
                        "This account has been disabled by an administrator.", "Dieses Konto wurde von einem Administrator deaktiviert."));
                }

                userId = deleted.id();
                transactions.executeWithoutResult(status -> reactivate(userId, pending, now));
            } else {
                userId = transactions.execute(status -> createUser(pending, now));
            }
        } catch (DuplicateKeyException ex) {
            // Aynı ad / e-postayla eşzamanlı iki kayıt: ikincisini unique index reddeder; 500 yerine diğer çakışmalarla aynı mesaj döner.
            String conflict = takenError(pending.userName(), pending.email());

            return new CompleteResult(null, conflict != null ? conflict : userNameTaken());
        }

        sendWelcomeEmail(pending.email(), pending.userName(), pending.displayName(), false);

        return new CompleteResult(auth.signIn(userId), null);
    }

    private int createUser(PendingRow pending, OffsetDateTime now) {
        int userId = jdbc.sql(INSERT_USER)
            .param("userName", pending.userName())
            .param("email", pending.email())
            .param("displayName", pending.displayName())
            .param("passwordHash", pending.passwordHash())
            .param("now", now)
            .query(Integer.class)
            .single();
        jdbc.sql(ADD_DEFAULT_ROLE).param("userId", userId).param("now", now).update();

        return userId;
    }

    private void reactivate(int userId, PendingRow pending, OffsetDateTime now) {
        jdbc.sql(REACTIVATE)
            .param("id", userId)
            .param("userName", pending.userName())
            .param("displayName", pending.displayName())
            .param("passwordHash", pending.passwordHash())
            .param("now", now)
            .update();
        // Silmede roller de silinmiş olabilir; rolü olmayan hesaba varsayılan rol verilir.
        Integer roles = jdbc.sql("SELECT COUNT(*) FROM matchforecast.user_roles WHERE user_id = :id").param("id", userId).query(Integer.class).single();
        if (roles == 0) {
            jdbc.sql(ADD_DEFAULT_ROLE).param("userId", userId).param("now", now).update();
        }
    }

    /*
     * Hoş geldin e-postası; arka planda gönderilir (SMTP yavaşlığı / hatası kaydı ve girişi bekletmez). Dil, isteği yapan sayfanın dilidir.
     */
    void sendWelcomeEmail(String email, String userNameRaw, String displayName, boolean viaGoogle) {
        String name = HtmlUtils.htmlEscape(displayName != null ? displayName : userNameRaw);
        String userName = HtmlUtils.htmlEscape(userNameRaw);
        String baseUrl = siteUrl.endsWith("/") ? siteUrl.substring(0, siteUrl.length() - 1) : siteUrl;
        String site = HtmlUtils.htmlEscape(baseUrl + "/?lang=" + Lang.code());
        String siteText = HtmlUtils.htmlEscape(baseUrl.replace("https://", "").replace("http://", ""));
        String button = "<p><a href=\"" + site + "\" style=\"display:inline-block;padding:10px 18px;border-radius:6px;background:#1e8a55;color:#fff;"
            + "text-decoration:none;font-weight:700\">";
        String subject = Lang.t("Maç Analiz'e hoş geldin", "Welcome to Match Forecast", "Willkommen bei Spielanalyse");
        String body = Lang.t(
            "<p>Merhaba " + name + ",</p>\n<p>Maç Analiz hesabın başarıyla oluşturuldu. Kayıt olduğun için teşekkürler!</p>\n"
                + (viaGoogle ? "<p>Google hesabınla giriş yapabilirsin.</p>\n"
                    : "<p>Kullanıcı adın <b>" + userName + "</b> ya da e-posta adresinle giriş yapabilirsin.</p>\n")
                + "<p>Her gün popüler maçlar için istatistiğe dayalı tahminleri, canlı skorları, puan durumunu ve oyuncu puanlarını bulabilirsin.</p>\n"
                + button + "Maç Analiz'e git</a></p>\n"
                + "<p>Site adresi: <a href=\"" + site + "\">" + siteText + "</a></p>\n"
                + "<p style=\"color:#777;font-size:12px\">Tahminler olasılık tahminidir; sonuç garantisi vermez ve bahis tavsiyesi değildir. "
                + "Bu hesabı sen açmadıysan bu e-postayı yanıtlayarak bize bildir.</p>",
            "<p>Hello " + name + ",</p>\n<p>Your Match Forecast account has been created successfully. Thank you for signing up!</p>\n"
                + (viaGoogle ? "<p>You can sign in with your Google account.</p>\n"
                    : "<p>You can sign in with your user name <b>" + userName + "</b> or your e-mail address.</p>\n")
                + "<p>Every day you will find statistics-based forecasts for the popular matches, live scores, standings and player ratings.</p>\n"
                + button + "Go to Match Forecast</a></p>\n"
                + "<p>Site address: <a href=\"" + site + "\">" + siteText + "</a></p>\n"
                + "<p style=\"color:#777;font-size:12px\">Forecasts are probability estimates; they do not guarantee results and are not betting advice. "
                + "If you did not create this account, please reply to this e-mail.</p>",
            "<p>Hallo " + name + ",</p>\n<p>dein Spielanalyse-Konto wurde erfolgreich erstellt. Danke für deine Registrierung!</p>\n"
                + (viaGoogle ? "<p>Du kannst dich mit deinem Google-Konto anmelden.</p>\n"
                    : "<p>Du kannst dich mit deinem Benutzernamen <b>" + userName + "</b> oder deiner E-Mail-Adresse anmelden.</p>\n")
                + "<p>Jeden Tag findest du hier statistikbasierte Prognosen für die beliebten Spiele, Live-Ergebnisse, Tabellen und Spielerbewertungen.</p>\n"
                + button + "Zu Spielanalyse</a></p>\n"
                + "<p>Adresse: <a href=\"" + site + "\">" + siteText + "</a></p>\n"
                + "<p style=\"color:#777;font-size:12px\">Prognosen sind Wahrscheinlichkeitsschätzungen; sie garantieren keine Ergebnisse und sind keine "
                + "Wettempfehlung. Wenn du dieses Konto nicht erstellt hast, antworte bitte auf diese E-Mail.</p>");

        mail.sendInBackground(List.of(email), subject, body, "Welcome e-mail for " + userNameRaw);
    }

    /*
     * Ad / e-posta dolu mu. Silinmiş hesabın e-postası boşta sayılır (yeniden kayıt o hesabı geri açar); kullanıcı adı ise yalnızca aynı e-postalı silinmiş hesabın kendisine açıktır.
     */
    private String takenError(String userName, String email) {
        if (Boolean.TRUE.equals(jdbc.sql(TAKEN_USER_NAME).param("userName", userName).param("email", email).query(Boolean.class).single())) {
            return userNameTaken();
        }

        if (Boolean.TRUE.equals(jdbc.sql(TAKEN_EMAIL).param("email", email).query(Boolean.class).single())) {
            return Lang.t("Bu e-posta adresiyle zaten bir hesap var. Giriş yapın veya şifrenizi sıfırlayın.",
                "An account with this e-mail already exists. Sign in or reset your password.",
                "Mit dieser E-Mail-Adresse gibt es bereits ein Konto. Melde dich an oder setze dein Passwort zurück.");
        }

        return null;
    }

    private static String userNameTaken() {
        return Lang.t("Bu kullanıcı adı kullanılıyor.", "This user name is already taken.", "Dieser Benutzername ist bereits vergeben.");
    }

    private Optional<PendingRow> findPending(String email) {
        return jdbc.sql("""
                SELECT email, user_name, display_name, password_hash, code_hash, attempts, expires_at
                FROM matchforecast.pending_registrations WHERE email = :email
                """)
            .param("email", email)
            .query((rs, row) -> new PendingRow(rs.getString("email"), rs.getString("user_name"), rs.getString("display_name"),
                rs.getString("password_hash"), rs.getString("code_hash"), rs.getInt("attempts"), rs.getObject("expires_at", OffsetDateTime.class)))
            .optional();
    }

    private void deletePending(String email) {
        jdbc.sql("DELETE FROM matchforecast.pending_registrations WHERE email = :email").param("email", email).update();
    }
}
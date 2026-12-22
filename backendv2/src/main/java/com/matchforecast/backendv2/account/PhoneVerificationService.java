package com.matchforecast.backendv2.account;

import java.nio.charset.StandardCharsets;
import java.security.InvalidKeyException;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.security.SecureRandom;
import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.HexFormat;
import java.util.Locale;
import java.util.Optional;
import java.util.concurrent.CompletableFuture;

import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;

import com.matchforecast.backendv2.admin.AdminGuard;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.sms.SmsSender;
import com.matchforecast.backendv2.web.Lang;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.http.HttpStatus;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;

/**
 * Yöneticinin kurtarma telefonu: SMS koduyla ekleme / değiştirme ve SMS ile şifre kurtarma; v1'deki PhoneVerificationService ile aynı kurallar ve aynı tablolar (v1 ile ortak).
 * - Numara düz metin tutulmaz: users.telephone, E.164 numaranın HMAC-SHA256'sıdır (anahtar Jwt__SecretKey'den türetilir; v1 ile aynı). Ekranda yalnızca maskeli hali (telephone_hint) görünür.
 * - Ekleme / değiştirme: kod yeni numaraya gider; doğrulanınca alanlar güncellenir. API'den silme yoktur.
 * - Kurtarma: e-posta + numara; kod doğruysa tek kullanımlık şifre sıfırlama token'ı verilir (e-postadaki bağlantıyla aynı akış). Şifre sıfırlansa da yöneticinin girişi 2FA kodunu ister.
 * - Kurtarma yanıtı her durumda aynıdır (hesap yok / yönetici değil / numara tutmuyor / bekleme süresi): hangi e-postanın yönetici olduğu ya da kayıtlı numara anlaşılmasın. SMS arka planda gönderilir, yanıt süresi de bilgi sızdırmasın.
 * - Kod 6 hane, Auth__PhoneCodeMinutes geçerli, en fazla MAX_ATTEMPTS deneme; aynı amaçla yeni kod Auth__PhoneCodeResendSeconds sonra istenebilir. Kod yalnızca hash olarak tutulur.
 */
@Service
public class PhoneVerificationService {

    public static final int CODE_LENGTH = 6;
    public static final int MAX_ATTEMPTS = 5;
    static final String CHANGE = "Change";
    static final String RECOVERY = "Recovery";
    private static final SecureRandom RANDOM = new SecureRandom();
    private static final Log LOG = LogFactory.getLog(PhoneVerificationService.class);

    private final JdbcClient jdbc;
    private final AuthService auth;
    private final AdminGuard adminGuard;
    private final SmsSender sms;
    private final Clock clock;
    private final byte[] hashKey;
    private final int codeMinutes;
    private final int resendSeconds;

    /**
     * Kayıtlı numaranın maskeli hali ve bekleyen değişiklik; v1'deki PhoneStatusResponse.
     *
     * @param hint Doğrulanmış numaranın maskeli hali; yoksa null
     * @param verified Doğrulanmış numara var mı
     * @param pendingHint Kodu gönderilmiş, doğrulanmamış numara; yoksa null
     * @param pendingExpiresAt Bekleyen kodun son geçerlilik anı
     */
    public record Status(String hint, boolean verified, String pendingHint, OffsetDateTime pendingExpiresAt) {
    }

    /**
     * @param hint Kodun gittiği numaranın maskeli hali
     * @param expiresAt Kodun son geçerlilik anı
     * @param codeLength Kod uzunluğu (6)
     */
    public record CodeSent(String hint, OffsetDateTime expiresAt, int codeLength) {
    }

    /**
     * @param sent Gönderildiyse kod bilgisi
     * @param error Hata metni
     * @param status HTTP kodu (202, 400, 409, 429)
     */
    public record StartResult(CodeSent sent, String error, HttpStatus status) {
    }

    /**
     * @param resetToken Şifre sıfırlama token'ı; hata varsa null
     * @param error Hata metni
     */
    public record RecoveryResult(String resetToken, String error) {
    }

    private record Pending(int userId, String phoneHash, String phoneHint, String codeHash, int attempts, OffsetDateTime createdAt,
                           OffsetDateTime expiresAt) {
    }

    /**
     * @param jdbc JDBC istemcisi
     * @param auth Şifre sıfırlama token'ı
     * @param adminGuard Yönetici kontrolü
     * @param sms SMS gönderici
     * @param clock Saat
     * @param jwtSecret Jwt__SecretKey (numara hash anahtarı bundan türetilir)
     * @param codeMinutes Auth__PhoneCodeMinutes
     * @param resendSeconds Auth__PhoneCodeResendSeconds
     */
    public PhoneVerificationService(JdbcClient jdbc, AuthService auth, AdminGuard adminGuard, SmsSender sms, Clock clock,
                                    @Value("${matchforecast.jwt.secret-key:}") String jwtSecret,
                                    @Value("${Auth__PhoneCodeMinutes:5}") int codeMinutes,
                                    @Value("${Auth__PhoneCodeResendSeconds:60}") int resendSeconds) {
        this.jdbc = jdbc;
        this.auth = auth;
        this.adminGuard = adminGuard;
        this.sms = sms;
        this.clock = clock;
        this.hashKey = sha256("phone:" + jwtSecret);
        this.codeMinutes = Math.max(1, codeMinutes);
        this.resendSeconds = Math.max(0, resendSeconds);
    }

    // ---------- Numara biçimi ----------

    /**
     * Numarayı E.164 biçimine çevirir; yönetici Türkiye dışında da olabilir.
     * Ülke kodlu yazım ("+44 7700 900123", "0044…") her ülke için kabul edilir: ülke kodu dahil 8–15 hane, ilk hane 0 olamaz.
     * Ülke kodsuz yazım Türkiye numarası sayılır ("0532 123 45 67", "5321234567" => "+905321234567").
     * Türkiye (+90) numarasında yalnızca cep (5XX) kabul edilir; ülke kodundan sonra yazılan yurt içi 0 atılır ("+90 0532…").
     *
     * @param input Kullanıcının yazdığı numara
     * @return E.164 numara; geçersizse null
     */
    public static String normalize(String input) {
        String text = input == null ? "" : input.strip();
        StringBuilder sb = new StringBuilder();
        for (char c : text.toCharArray()) {
            if (c >= '0' && c <= '9') {
                sb.append(c);
            }
        }

        String digits = sb.toString();
        boolean international = text.startsWith("+") || digits.startsWith("00");
        if (digits.startsWith("00")) {
            digits = digits.substring(2);
        }

        if (!international) {
            if (digits.length() == 11 && digits.charAt(0) == '0') {
                digits = "9" + digits;
            } else if (digits.length() == 10) {
                digits = "90" + digits;
            } else {
                return null;
            }
        }

        if (digits.startsWith("900")) {
            digits = "90" + digits.substring(3);
        }

        if (digits.startsWith("90")) {
            return digits.length() == 12 && digits.charAt(2) == '5' ? "+" + digits : null;
        }

        return digits.length() >= 8 && digits.length() <= 15 && digits.charAt(0) != '0' ? "+" + digits : null;
    }

    /**
     * Maskeli gösterim: "+905321234567" => "+90 5** *** ** 67"; diğer ülkelerde ilk 3 ve son 2 hane görünür ("+447700900123" => "+447 ******* 23").
     *
     * @param e164 E.164 numara
     * @return Maskeli numara
     */
    public static String hint(String e164) {
        String last = e164.substring(e164.length() - 2);

        return e164.startsWith("+90")
            ? "+90 " + e164.charAt(3) + "** *** ** " + last
            : e164.substring(0, 4) + " " + "*".repeat(e164.length() - 6) + " " + last;
    }

    /**
     * users.telephone ve phone_verifications.phone_hash biçimi: HMAC-SHA256 (hex, küçük harf); v1 ile aynı anahtar ve sonuç.
     *
     * @param e164 E.164 numara
     * @return 64 karakterlik hash
     */
    public String hash(String e164) {
        try {
            Mac mac = Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec(hashKey, "HmacSHA256"));

            return HexFormat.of().formatHex(mac.doFinal(e164.getBytes(StandardCharsets.UTF_8)));
        } catch (NoSuchAlgorithmException | InvalidKeyException ex) {
            throw new IllegalStateException(ex);
        }
    }

    // ---------- Yönetici: kendi telefonu (/me/phone) ----------

    /**
     * @param userId Kullanıcı
     * @return Aktif ve silinmemişse true
     */
    public boolean isActiveUser(int userId) {
        return jdbc.sql("select count(*) from matchforecast.users where id = :id and is_active and not is_deleted")
            .param("id", userId)
            .query(Long.class)
            .single() > 0;
    }

    /**
     * @param userId Yönetici
     * @return Kayıtlı numaranın maskeli hali ve bekleyen değişiklik
     */
    public Status status(int userId) {
        Object[] user = jdbc.sql("select telephone_verified, telephone_hint from matchforecast.users where id = :id")
            .param("id", userId)
            .query((rs, row) -> new Object[] {rs.getBoolean(1), rs.getString(2)})
            .single();
        boolean verified = (Boolean) user[0];
        Pending pending = pending(userId, CHANGE).filter(p -> p.expiresAt().isAfter(now())).orElse(null);

        return new Status(verified ? (String) user[1] : null, verified, pending == null ? null : pending.phoneHint(),
            pending == null ? null : pending.expiresAt());
    }

    /**
     * Ekleme / değiştirmenin 1. adımı: yeni numaraya kod gönderir; kayıtlı numara henüz değişmez.
     * SMS beklenerek gönderilir: gönderilemezse yönetici hemen hata görür, kodsuz bekleyip süresini doldurmaz.
     *
     * @param userId Yönetici
     * @param phone Yeni numara
     * @return Sonuç (202 gönderildi; 400 geçersiz numara / SMS gönderilemedi; 409 zaten kayıtlı; 429 bekleme süresi)
     */
    public StartResult startChange(int userId, String phone) {
        String e164 = normalize(phone);
        if (e164 == null) {
            return new StartResult(null, invalidPhoneMessage(), HttpStatus.BAD_REQUEST);
        }

        String hash = hash(e164);
        boolean registered = jdbc.sql("select count(*) from matchforecast.users where id = :id and telephone_verified and telephone = :hash")
            .param("id", userId)
            .param("hash", hash)
            .query(Long.class)
            .single() > 0;
        if (registered) {
            return new StartResult(null, Lang.t("Bu numara zaten kayıtlı ve doğrulanmış.", "This number is already registered and verified.",
                "Diese Nummer ist bereits registriert und bestätigt."),
                HttpStatus.CONFLICT);
        }

        Integer wait = waitSeconds(userId, CHANGE);
        if (wait != null) {
            return new StartResult(null, waitMessage(wait), HttpStatus.TOO_MANY_REQUESTS);
        }

        String code = newCode();
        CodeSent sent = save(userId, CHANGE, hash, hint(e164), code);
        try {
            sms.send(e164, message(code));
        } catch (RuntimeException ex) {
            LOG.error("Phone verification SMS could not be sent. UserId: " + userId, ex);
            // Gönderilmeyen kodun satırı kalmasın.
            delete(userId, CHANGE);

            return new StartResult(null, Lang.t("SMS gönderilemedi; numarayı kontrol edip biraz sonra tekrar deneyin.",
                "The SMS could not be sent; check the number and try again later.",
                "Die SMS konnte nicht gesendet werden; prüfe die Nummer und versuche es später erneut."), HttpStatus.BAD_REQUEST);
        }

        return new StartResult(sent, null, HttpStatus.ACCEPTED);
    }

    /**
     * Ekleme / değiştirmenin 2. adımı: kod doğruysa numara (hash'i ve maskeli hali) kullanıcıya yazılır.
     *
     * @param userId Yönetici
     * @param code SMS ile gelen kod
     * @return null: doğrulandı; değilse kullanıcıya gösterilecek hata metni
     */
    public String verifyChange(int userId, String code) {
        Pending pending = pending(userId, CHANGE).orElse(null);
        String error = checkCode(pending, CHANGE, code);
        if (error != null) {
            return error;
        }

        jdbc.sql("""
                update matchforecast.users set telephone = :hash, telephone_hint = :hint, telephone_verified = true, updated_at = :now
                where id = :id
                """)
            .param("id", userId)
            .param("hash", pending.phoneHash())
            .param("hint", pending.phoneHint())
            .param("now", now())
            .update();
        delete(userId, CHANGE);
        LOG.info("Recovery phone verified. UserId: " + userId);

        return null;
    }

    // ---------- SMS ile şifre kurtarma (/auth/phone-recovery) ----------

    /**
     * Kurtarmanın 1. adımı: e-posta aktif bir yöneticiye aitse ve numara kayıtlı doğrulanmış numarayla eşleşirse o numaraya kod gönderir. Yanıt her durumda aynıdır.
     *
     * @param email Hesabın e-postası
     * @param phone Hesaptaki numara
     * @return Gönderilmiş gibi yanıt; numara geçersizse null
     */
    public CodeSent startRecovery(String email, String phone) {
        String e164 = normalize(phone);
        if (e164 == null) {
            return null;
        }

        String hint = hint(e164);
        CodeSent decoy = new CodeSent(hint, now().plusMinutes(codeMinutes), CODE_LENGTH);
        String hash = hash(e164);
        Optional<Integer> user = jdbc.sql("""
                select id from matchforecast.users
                where email = :email and is_active and not is_deleted and telephone_verified and telephone = :hash
                """)
            .param("email", email.strip().toLowerCase(Locale.ROOT))
            .param("hash", hash)
            .query(Integer.class)
            .optional()
            .filter(adminGuard::isAdmin);
        if (user.isEmpty() || waitSeconds(user.get(), RECOVERY) != null) {
            return decoy;
        }

        int userId = user.get();
        String code = newCode();
        CodeSent sent = save(userId, RECOVERY, hash, hint, code);
        // Dil isteğin dilidir; arka plan iş parçacığında istek yok, burada hesaplanır.
        String message = message(code);
        CompletableFuture.runAsync(() -> {
            try {
                sms.send(e164, message);
            } catch (RuntimeException ex) {
                LOG.error("Password recovery SMS could not be sent. UserId: " + userId, ex);
            }
        });

        return sent;
    }

    /**
     * Kurtarmanın 2. adımı: kod doğruysa tek kullanımlık şifre sıfırlama token'ı döner (POST /auth/reset-password ile kullanılır).
     *
     * @param email Hesabın e-postası
     * @param code SMS ile gelen kod
     * @return Token ya da hata metni
     */
    public RecoveryResult verifyRecovery(String email, String code) {
        Integer userId = jdbc.sql("""
                select pv.user_id from matchforecast.phone_verifications pv join matchforecast.users u on u.id = pv.user_id
                where u.email = :email and pv.purpose = :purpose
                """)
            .param("email", email.strip().toLowerCase(Locale.ROOT))
            .param("purpose", RECOVERY)
            .query(Integer.class)
            .optional()
            .orElse(null);
        Pending pending = userId == null ? null : pending(userId, RECOVERY).orElse(null);
        String error = checkCode(pending, RECOVERY, code);
        if (error != null) {
            return new RecoveryResult(null, error);
        }

        delete(userId, RECOVERY);
        // Kod gönderildikten sonra hesap kapatılmış ya da numara değişmiş olabilir.
        boolean stillValid = jdbc.sql("""
                select count(*) from matchforecast.users
                where id = :id and is_active and not is_deleted and telephone_verified and telephone = :hash
                """)
            .param("id", userId)
            .param("hash", pending.phoneHash())
            .query(Long.class)
            .single() > 0;
        if (!stillValid) {
            return new RecoveryResult(null, expiredMessage());
        }

        LOG.info("Password recovery by SMS verified. UserId: " + userId);

        return new RecoveryResult(auth.createPasswordResetToken(userId), null);
    }

    // ---------- Ortak ----------

    /**
     * @return Son kod Auth__PhoneCodeResendSeconds içinde gönderildiyse (ve süresi dolmadıysa) kalan saniye; yoksa null
     */
    private Integer waitSeconds(int userId, String purpose) {
        Pending pending = pending(userId, purpose).orElse(null);
        OffsetDateTime now = now();
        if (pending == null) {
            return null;
        }

        OffsetDateTime readyAt = pending.createdAt().plusSeconds(resendSeconds);
        if (readyAt.isAfter(now) && pending.expiresAt().isAfter(now)) {
            return (int) Math.ceil(Duration.between(now, readyAt).toMillis() / 1000.0);
        }

        return null;
    }

    /**
     * Kullanıcı ve amaç başına tek satır: yeni kod eskisinin yerine geçer (deneme sayısı sıfırlanır).
     */
    private CodeSent save(int userId, String purpose, String phoneHash, String hint, String code) {
        OffsetDateTime now = now();
        OffsetDateTime expiresAt = now.plusMinutes(codeMinutes);
        jdbc.sql("""
                insert into matchforecast.phone_verifications (user_id, purpose, phone_hash, phone_hint, code_hash, attempts, created_at, expires_at)
                values (:userId, :purpose, :phoneHash, :hint, :codeHash, 0, :now, :expiresAt)
                on conflict (user_id, purpose) do update set phone_hash = excluded.phone_hash, phone_hint = excluded.phone_hint,
                    code_hash = excluded.code_hash, attempts = 0, created_at = excluded.created_at, expires_at = excluded.expires_at
                """)
            .param("userId", userId)
            .param("purpose", purpose)
            .param("phoneHash", phoneHash)
            .param("hint", hint)
            .param("codeHash", hashCode(code))
            .param("now", now)
            .param("expiresAt", expiresAt)
            .update();

        return new CodeSent(hint, expiresAt, CODE_LENGTH);
    }

    /**
     * @return null: kod doğru (satır çağıranda silinir). Yanlışsa deneme sayılır; hak bitince satır silinir.
     */
    private String checkCode(Pending pending, String purpose, String code) {
        if (pending == null || !pending.expiresAt().isAfter(now())) {
            return expiredMessage();
        }

        String digits = code == null ? "" : code.replaceAll("[^0-9]", "");
        if (MessageDigest.isEqual(hashCode(digits).getBytes(StandardCharsets.US_ASCII), pending.codeHash().getBytes(StandardCharsets.US_ASCII))) {
            return null;
        }

        int attempts = pending.attempts() + 1;
        if (attempts >= MAX_ATTEMPTS) {
            delete(pending.userId(), purpose);

            return Lang.t("Çok fazla hatalı deneme. Yeni kod isteyin.", "Too many wrong attempts. Request a new code.",
                "Zu viele Fehlversuche. Fordere einen neuen Code an.");
        }

        jdbc.sql("update matchforecast.phone_verifications set attempts = :attempts where user_id = :userId and purpose = :purpose")
            .param("attempts", attempts)
            .param("userId", pending.userId())
            .param("purpose", purpose)
            .update();

        return Lang.t("Kod hatalı. Kalan deneme: " + (MAX_ATTEMPTS - attempts) + ".", "Wrong code. Attempts left: " + (MAX_ATTEMPTS - attempts) + ".",
            "Falscher Code. Verbleibende Versuche: " + (MAX_ATTEMPTS - attempts) + ".");
    }

    private Optional<Pending> pending(int userId, String purpose) {
        return jdbc.sql("""
                select user_id, phone_hash, phone_hint, code_hash, attempts, created_at, expires_at
                from matchforecast.phone_verifications where user_id = :userId and purpose = :purpose
                """)
            .param("userId", userId)
            .param("purpose", purpose)
            .query((rs, row) -> new Pending(rs.getInt("user_id"), rs.getString("phone_hash"), rs.getString("phone_hint"), rs.getString("code_hash"),
                rs.getInt("attempts"), istanbul(rs.getObject("created_at", OffsetDateTime.class)), istanbul(rs.getObject("expires_at", OffsetDateTime.class))))
            .optional();
    }

    private void delete(int userId, String purpose) {
        jdbc.sql("delete from matchforecast.phone_verifications where user_id = :userId and purpose = :purpose")
            .param("userId", userId)
            .param("purpose", purpose)
            .update();
    }

    private OffsetDateTime now() {
        return OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL));
    }

    private static OffsetDateTime istanbul(OffsetDateTime value) {
        return value.atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime();
    }

    private static String newCode() {
        return String.format(Locale.ROOT, "%06d", RANDOM.nextInt(1_000_000));
    }

    /**
     * @param code Kod
     * @return SHA-256 (hex, küçük harf); v1 ile aynı
     */
    static String hashCode(String code) {
        return HexFormat.of().formatHex(sha256(code));
    }

    private static byte[] sha256(String text) {
        try {
            return MessageDigest.getInstance("SHA-256").digest(text.getBytes(StandardCharsets.UTF_8));
        } catch (NoSuchAlgorithmException ex) {
            throw new IllegalStateException(ex);
        }
    }

    /**
     * SMS metni; kod başta (telefonların otomatik kod okuması kolay yakalasın).
     */
    private String message(String code) {
        return Lang.t(code + " Maç Analiz doğrulama kodun. " + codeMinutes + " dakika geçerli. Kimseyle paylaşma.",
            code + " is your Match Forecast verification code. It is valid for " + codeMinutes + " minutes. Do not share it.",
            code + " ist dein Spielanalyse-Code. Er gilt " + codeMinutes + " Minuten. Teile ihn mit niemandem.");
    }

    /**
     * @return Geçersiz numara mesajı
     */
    public static String invalidPhoneMessage() {
        return Lang.t("Geçerli bir cep telefonu girin: ülke kodunu seçip numarayı yazın (ör. +90 532 123 45 67, +44 7700 900123).",
            "Enter a valid mobile number: choose the country code and type the number (e.g. +90 532 123 45 67, +44 7700 900123).",
            "Gib eine gültige Handynummer ein: Wähle die Landesvorwahl und tippe die Nummer (z. B. +49 1512 3456789).");
    }

    private static String expiredMessage() {
        return Lang.t("Kodun süresi doldu ya da kod istenmedi. Yeni kod isteyin.", "The code has expired or was not requested. Request a new code.",
            "Der Code ist abgelaufen oder wurde nicht angefordert. Fordere einen neuen Code an.");
    }

    private static String waitMessage(int seconds) {
        return Lang.t("Yeni kod için " + seconds + " sn bekleyin.", "Wait " + seconds + " s before requesting a new code.",
            "Warte " + seconds + " Sek., bevor du einen neuen Code anforderst.");
    }
}
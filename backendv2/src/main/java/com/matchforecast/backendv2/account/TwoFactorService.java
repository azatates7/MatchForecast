package com.matchforecast.backendv2.account;

import java.awt.image.BufferedImage;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.UncheckedIOException;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.time.Instant;
import java.time.temporal.ChronoUnit;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Base64;
import java.util.HexFormat;
import java.util.List;
import java.util.Locale;

import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;
import javax.imageio.ImageIO;

import com.google.zxing.WriterException;
import com.google.zxing.qrcode.decoder.ErrorCorrectionLevel;
import com.google.zxing.qrcode.encoder.ByteMatrix;
import com.google.zxing.qrcode.encoder.Encoder;
import com.matchforecast.backendv2.config.JwtProperties;
import com.matchforecast.backendv2.settings.AppSettingsCrypto;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.core.env.Environment;
import org.springframework.stereotype.Service;

/**
 * İki adımlı doğrulama (TOTP); v1'deki TwoFactorService ile aynı kurallar ve aynı kolonlar, yani v1'de kurulan 2FA v2'de, v2'de kurulan v1'de çalışır.
 * - Kurulum: setup yeni bir secret üretir (AppSettings__EncryptionKey ile şifreli saklanır, enabled=false); kullanıcı QR'ı authenticator uygulamasıyla okutur ve uygulamadaki kodla enable'ı çağırır. Kod doğruysa açılır ve 8 kurtarma kodu bir kez gösterilir.
 * - Giriş: şifre doğruysa ve 2FA açıksa token yerine kısa ömürlü bir "challenge" token verilir. Token HMAC-SHA256 ile imzalıdır (anahtar Jwt__SecretKey'den türetilir, v1 ile aynı) ve yalnızca kullanıcı id'si ile bitiş zamanını taşır; kendisi giriş yetkisi vermez.
 * - Kod: 6 haneli TOTP (aynı kod ikinci kez kabul edilmez) veya tek kullanımlık kurtarma kodu.
 * - Kaydetmek çağıranın işidir (kullanıcı JPA ile yönetilen nesnedir, işlem sonunda yazılır).
 */
@Service
public class TwoFactorService {

    public static final int RECOVERY_CODE_COUNT = 8;

    // Karışan karakterler (0/O, 1/I/L) yok.
    private static final String RECOVERY_ALPHABET = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    private static final SecureRandom RANDOM = new SecureRandom();
    private static final int QR_MODULE_PIXELS = 6;
    private static final int QR_QUIET_ZONE = 4;

    /**
     * Giriş ikinci adımı için verilen challenge.
     *
     * @param twoFactorRequired Her zaman true (frontend bu alana bakar)
     * @param twoFactorToken İmzalı token
     * @param expiresAt Bitiş zamanı
     * @param expiresInSeconds Aynı süre; ekran geri sayımı bununla kurar, cihazın saati yanlış olsa da süre doğru işler
     */
    public record Challenge(boolean twoFactorRequired, String twoFactorToken, Instant expiresAt, int expiresInSeconds) {
    }

    /**
     * @param enabled 2FA açık mı
     * @param recoveryCodesLeft Kalan kurtarma kodu
     */
    public record Status(boolean enabled, int recoveryCodesLeft) {
    }

    /**
     * @param secret Elle girmek için 4'erli gruplanmış Base32 secret
     * @param otpAuthUri QR içeriği
     * @param qrCodePng QR kodu (data:image/png;base64,...)
     */
    public record Setup(String secret, String otpAuthUri, String qrCodePng) {
    }

    private final JwtProperties jwt;
    private final Environment environment;
    private final String issuer;
    private final int challengeMinutes;
    private volatile AppSettingsCrypto crypto;

    /**
     * @param jwt JWT ayarları (challenge imza anahtarı)
     * @param environment Spring ortamı (AppSettings__EncryptionKey yalnızca gerektiğinde okunur)
     * @param issuer Authenticator uygulamasında görünen ad
     * @param challengeMinutes Challenge geçerlilik süresi (dakika)
     */
    public TwoFactorService(JwtProperties jwt, Environment environment,
                            @Value("${matchforecast.auth.two-factor-issuer:MatchForecast}") String issuer,
                            @Value("${matchforecast.auth.two-factor-challenge-minutes:1}") int challengeMinutes) {
        this.jwt = jwt;
        this.environment = environment;
        this.issuer = issuer;
        this.challengeMinutes = challengeMinutes;
    }

    // ---------- Giriş ikinci adımı ----------

    /**
     * @param user Şifre adımını geçen kullanıcı
     * @param now Şu an
     * @return İmzalı challenge
     */
    public Challenge createChallenge(UserAccount user, Instant now) {
        int minutes = Math.max(1, challengeMinutes);
        Instant expires = now.plus(minutes, ChronoUnit.MINUTES);
        String payload = user.getId() + ":" + expires.getEpochSecond();
        Base64.Encoder encoder = Base64.getUrlEncoder().withoutPadding();
        String token = encoder.encodeToString(payload.getBytes(StandardCharsets.UTF_8)) + "." + encoder.encodeToString(sign(payload));

        return new Challenge(true, token, expires.truncatedTo(ChronoUnit.SECONDS), minutes * 60);
    }

    /**
     * @param token Challenge token
     * @param now Şu an
     * @return İmza ve süre geçerliyse kullanıcı id'si; değilse null
     */
    public Integer readChallenge(String token, Instant now) {
        String[] parts = token == null ? new String[0] : token.split("\\.", -1);
        if (parts.length != 2) {
            return null;
        }

        try {
            String payload = new String(Base64.getUrlDecoder().decode(parts[0]), StandardCharsets.UTF_8);
            byte[] signature = Base64.getUrlDecoder().decode(parts[1]);
            if (!MessageDigest.isEqual(signature, sign(payload))) {
                return null;
            }

            String[] fields = payload.split(":", -1);
            if (fields.length != 2 || !fields[0].matches("\\d+") || !fields[1].matches("\\d+")) {
                return null;
            }

            if (now.getEpochSecond() > Long.parseLong(fields[1])) {
                return null;
            }

            return Integer.valueOf(fields[0]);
        } catch (IllegalArgumentException ex) {
            return null;
        }
    }

    /**
     * HMAC-SHA256; anahtar SHA256("2fa-challenge:" + Jwt__SecretKey), v1 ile aynı.
     *
     * @param payload İmzalanacak metin
     * @return İmza
     */
    private byte[] sign(String payload) {
        try {
            byte[] key = MessageDigest.getInstance("SHA-256").digest(("2fa-challenge:" + jwt.secretKey()).getBytes(StandardCharsets.UTF_8));
            Mac mac = Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec(key, "HmacSHA256"));

            return mac.doFinal(payload.getBytes(StandardCharsets.UTF_8));
        } catch (GeneralSecurityException ex) {
            throw new IllegalStateException(ex);
        }
    }

    // ---------- Kod doğrulama ----------

    /**
     * 6 haneli TOTP veya kurtarma kodu. Doğruysa kullanıcı üzerinde gerekli değişiklik yapılır (son adım / kullanılan kurtarma kodu silinir).
     *
     * @param user Kullanıcı
     * @param code Kod
     * @param now Şu an
     * @param requireEnabled false: kurulum onayı (secret var, henüz kapalı; kurtarma kodu kabul edilmez)
     * @return Kod doğru mu
     */
    public boolean verifyCode(UserAccount user, String code, Instant now, boolean requireEnabled) {
        if (user.getTwoFactorSecret() == null || (requireEnabled && !user.isTwoFactorEnabled())) {
            return false;
        }

        byte[] secret = Base64.getDecoder().decode(crypto().decrypt(user.getTwoFactorSecret()));
        Long step = Totp.verify(secret, code, now, user.getTwoFactorLastUsedStep());
        if (step != null) {
            user.setTwoFactorLastUsedStep(step);

            return true;
        }

        return requireEnabled && tryUseRecoveryCode(user, code);
    }

    /**
     * @param user Kullanıcı
     * @param code Kurtarma kodu (tire / boşluk / küçük harf fark etmez)
     * @return Kod geçerliyse true; kod listeden silinir
     */
    private static boolean tryUseRecoveryCode(UserAccount user, String code) {
        String normalized = normalizeRecoveryCode(code);
        if (normalized.length() != 8 || user.getTwoFactorRecoveryCodes() == null || user.getTwoFactorRecoveryCodes().isEmpty()) {
            return false;
        }

        List<String> hashes = new ArrayList<>(Arrays.stream(user.getTwoFactorRecoveryCodes().split(";")).filter(hash -> !hash.isEmpty()).toList());
        if (!hashes.remove(hashRecoveryCode(normalized))) {
            return false;
        }

        user.setTwoFactorRecoveryCodes(String.join(";", hashes));

        return true;
    }

    // ---------- Kurulum / yönetim (/api/v2/me/2fa) ----------

    /**
     * @param user Kullanıcı
     * @return Durum
     */
    public static Status status(UserAccount user) {
        return new Status(user.isTwoFactorEnabled(), user.isTwoFactorEnabled() ? countRecoveryCodes(user) : 0);
    }

    /**
     * Yeni secret (önceki onaylanmamış kurulumun yerine geçer); 2FA zaten açıksa çağıran engeller.
     *
     * @param user Kullanıcı
     * @return QR ve secret
     */
    public Setup setup(UserAccount user) {
        byte[] secret = Totp.newSecret();
        user.setTwoFactorSecret(crypto().encrypt(Base64.getEncoder().encodeToString(secret)));
        user.setTwoFactorEnabled(false);
        user.setTwoFactorRecoveryCodes(null);
        user.setTwoFactorLastUsedStep(null);

        String uri = Totp.otpAuthUri(issuer, user.getUserName(), secret);
        String base32 = Totp.toBase32(secret);
        List<String> groups = new ArrayList<>();
        for (int i = 0; i < base32.length(); i += 4) {
            groups.add(base32.substring(i, Math.min(base32.length(), i + 4)));
        }

        return new Setup(String.join(" ", groups), uri, "data:image/png;base64," + Base64.getEncoder().encodeToString(qrPng(uri)));
    }

    /**
     * Kurulumu onaylar.
     *
     * @param user Kullanıcı
     * @param code Authenticator'daki kod
     * @param now Şu an
     * @return Kod doğruysa kurtarma kodları (2FA açılır); değilse null
     */
    public List<String> enable(UserAccount user, String code, Instant now) {
        if (user.isTwoFactorEnabled() || !verifyCode(user, code, now, false)) {
            return null;
        }

        user.setTwoFactorEnabled(true);

        return newRecoveryCodes(user);
    }

    /**
     * @param user Kullanıcı
     */
    public static void disable(UserAccount user) {
        user.setTwoFactorEnabled(false);
        user.setTwoFactorSecret(null);
        user.setTwoFactorRecoveryCodes(null);
        user.setTwoFactorLastUsedStep(null);
    }

    /**
     * Yeni kurtarma kodları üretir (eskiler geçersiz olur); düz halleri yalnızca bu dönüşte görülür.
     *
     * @param user Kullanıcı
     * @return Kodlar (XXXX-XXXX)
     */
    public static List<String> newRecoveryCodes(UserAccount user) {
        List<String> codes = new ArrayList<>();
        for (int i = 0; i < RECOVERY_CODE_COUNT; i++) {
            codes.add(newRecoveryCode());
        }

        user.setTwoFactorRecoveryCodes(String.join(";", codes.stream().map(code -> hashRecoveryCode(normalizeRecoveryCode(code))).toList()));

        return codes;
    }

    private static int countRecoveryCodes(UserAccount user) {
        String codes = user.getTwoFactorRecoveryCodes();

        return codes == null ? 0 : (int) Arrays.stream(codes.split(";")).filter(hash -> !hash.isEmpty()).count();
    }

    private static String newRecoveryCode() {
        char[] chars = new char[8];
        for (int i = 0; i < chars.length; i++) {
            chars[i] = RECOVERY_ALPHABET.charAt(RANDOM.nextInt(RECOVERY_ALPHABET.length()));
        }

        return new String(chars, 0, 4) + "-" + new String(chars, 4, 4);
    }

    static String normalizeRecoveryCode(String code) {
        StringBuilder normalized = new StringBuilder();
        for (char c : (code == null ? "" : code).toCharArray()) {
            if (Character.isLetterOrDigit(c)) {
                normalized.append(c);
            }
        }

        return normalized.toString().toUpperCase(Locale.ROOT);
    }

    static String hashRecoveryCode(String normalized) {
        try {
            return HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(normalized.getBytes(StandardCharsets.UTF_8)));
        } catch (GeneralSecurityException ex) {
            throw new IllegalStateException(ex);
        }
    }

    /**
     * V1'deki QRCoder çıktısına denk: hata düzeltme M, modül başına 6 piksel, 4 modül kenar boşluğu, siyah / beyaz PNG.
     *
     * @param text QR içeriği
     * @return PNG
     */
    static byte[] qrPng(String text) {
        ByteMatrix matrix;
        try {
            matrix = Encoder.encode(text, ErrorCorrectionLevel.M).getMatrix();
        } catch (WriterException ex) {
            throw new IllegalStateException(ex);
        }

        int modules = matrix.getWidth() + 2 * QR_QUIET_ZONE;
        int size = modules * QR_MODULE_PIXELS;
        BufferedImage image = new BufferedImage(size, size, BufferedImage.TYPE_BYTE_BINARY);
        for (int y = 0; y < size; y++) {
            for (int x = 0; x < size; x++) {
                int moduleX = x / QR_MODULE_PIXELS - QR_QUIET_ZONE;
                int moduleY = y / QR_MODULE_PIXELS - QR_QUIET_ZONE;
                boolean dark = moduleX >= 0 && moduleY >= 0 && moduleX < matrix.getWidth() && moduleY < matrix.getHeight() && matrix.get(moduleX, moduleY) == 1;
                image.setRGB(x, y, dark ? 0xFF000000 : 0xFFFFFFFF);
            }
        }

        ByteArrayOutputStream png = new ByteArrayOutputStream();
        try {
            ImageIO.write(image, "png", png);
        } catch (IOException ex) {
            throw new UncheckedIOException(ex);
        }

        return png.toByteArray();
    }

    /**
     * Secret şifrelemesi; anahtar yalnızca gerektiğinde okunur (testlerde ve 2FA kullanılmadığında giriş akışı anahtarsız da çalışsın).
     *
     * @return AES-GCM şifreleyici (v1'in AppSettings__EncryptionKey anahtarı)
     */
    private AppSettingsCrypto crypto() {
        AppSettingsCrypto current = crypto;
        if (current == null) {
            current = new AppSettingsCrypto(environment.getProperty("AppSettings__EncryptionKey", ""));
            crypto = current;
        }

        return current;
    }
}
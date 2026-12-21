package com.matchforecast.backendv2.account;

import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.time.Instant;

import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;

/**
 * TOTP (RFC 6238): HMAC-SHA1, 30 saniyelik adım, 6 haneli kod; v1'deki Totp ile aynı.
 * Google Authenticator, Microsoft Authenticator, 1Password vb. ile uyumludur; telefon saatindeki küçük fark için bir önceki ve bir sonraki adım da kabul edilir (±30 sn).
 * Secret 20 byte rastgele değerdir; kullanıcıya Base32 (RFC 4648, dolgusuz) olarak gösterilir.
 */
public final class Totp {

    public static final int DIGITS = 6;
    public static final int STEP_SECONDS = 30;

    private static final String BASE32_ALPHABET = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private static final SecureRandom RANDOM = new SecureRandom();

    private Totp() {
    }

    /**
     * @return Yeni 20 byte secret
     */
    public static byte[] newSecret() {
        byte[] secret = new byte[20];
        RANDOM.nextBytes(secret);

        return secret;
    }

    /**
     * @param time Zaman
     * @return O anın adım numarası
     */
    public static long stepAt(Instant time) {
        return time.getEpochSecond() / STEP_SECONDS;
    }

    /**
     * @param secret Secret
     * @param step Adım
     * @return 6 haneli kod
     */
    public static String code(byte[] secret, long step) {
        byte[] counter = new byte[8];
        long value = step;
        for (int i = 7; i >= 0; i--) {
            counter[i] = (byte) (value & 0xFF);
            value >>= 8;
        }

        byte[] hash;
        try {
            Mac mac = Mac.getInstance("HmacSHA1");
            mac.init(new SecretKeySpec(secret, "HmacSHA1"));
            hash = mac.doFinal(counter);
        } catch (GeneralSecurityException ex) {
            throw new IllegalStateException(ex);
        }

        int offset = hash[hash.length - 1] & 0x0F;
        int binary = ((hash[offset] & 0x7F) << 24) | ((hash[offset + 1] & 0xFF) << 16) | ((hash[offset + 2] & 0xFF) << 8) | (hash[offset + 3] & 0xFF);

        return String.format("%06d", binary % 1_000_000);
    }

    /**
     * Kodu doğrular; lastUsedStep ve öncesi kabul edilmez (aynı kodun tekrar kullanımı).
     *
     * @param secret Secret
     * @param code Kullanıcının girdiği kod (rakam dışı karakterler atlanır)
     * @param now Şu an
     * @param lastUsedStep Son kullanılan adım; yoksa null
     * @return Eşleşen adım; geçersizse null
     */
    public static Long verify(byte[] secret, String code, Instant now, Long lastUsedStep) {
        String normalized = code == null ? "" : code.replaceAll("[^0-9]", "");
        if (normalized.length() != DIGITS) {
            return null;
        }

        long current = stepAt(now);
        for (long step = current - 1; step <= current + 1; step++) {
            if (lastUsedStep != null && step <= lastUsedStep) {
                continue;
            }

            if (MessageDigest.isEqual(code(secret, step).getBytes(StandardCharsets.US_ASCII), normalized.getBytes(StandardCharsets.US_ASCII))) {
                return step;
            }
        }

        return null;
    }

    /**
     * @param data Byte dizisi
     * @return Base32 (RFC 4648, dolgusuz)
     */
    public static String toBase32(byte[] data) {
        StringBuilder text = new StringBuilder((data.length * 8 + 4) / 5);
        int buffer = 0;
        int bits = 0;
        for (byte b : data) {
            buffer = (buffer << 8) | (b & 0xFF);
            bits += 8;
            while (bits >= 5) {
                text.append(BASE32_ALPHABET.charAt((buffer >> (bits - 5)) & 31));
                bits -= 5;
            }
        }

        if (bits > 0) {
            text.append(BASE32_ALPHABET.charAt((buffer << (5 - bits)) & 31));
        }

        return text.toString();
    }

    /**
     * QR kodun içeriği; authenticator uygulaması bunu tarar.
     *
     * @param issuer Uygulamada görünen ad
     * @param account Hesap adı
     * @param secret Secret
     * @return otpauth://totp/Issuer:account?secret=...
     */
    public static String otpAuthUri(String issuer, String account, byte[] secret) {
        return "otpauth://totp/" + escape(issuer) + ":" + escape(account)
            + "?secret=" + toBase32(secret) + "&issuer=" + escape(issuer) + "&algorithm=SHA1&digits=" + DIGITS + "&period=" + STEP_SECONDS;
    }

    /**
     * .NET'in Uri.EscapeDataString'i gibi: boşluk %20 olur ("+" değil).
     *
     * @param value Metin
     * @return Kodlanmış metin
     */
    private static String escape(String value) {
        return URLEncoder.encode(value, StandardCharsets.UTF_8).replace("+", "%20").replace("*", "%2A").replace("%7E", "~");
    }
}
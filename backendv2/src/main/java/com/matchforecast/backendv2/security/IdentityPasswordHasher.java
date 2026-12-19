package com.matchforecast.backendv2.security;

import java.nio.ByteBuffer;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.Base64;

import javax.crypto.SecretKeyFactory;
import javax.crypto.spec.PBEKeySpec;

/**
 * V1'in kullandığı ASP.NET Core Identity PasswordHasher ile aynı biçimde şifre hash'i.
 * V3 (0x01): prf (uint32) | iterasyon (uint32) | salt uzunluğu (uint32) | salt | alt anahtar; sayılar big-endian.
 * V2 (0x00): PBKDF2-HMAC-SHA1, 1000 iterasyon, 16 byte salt, 32 byte alt anahtar (çok eski hash'ler).
 * Yeni hash'ler .NET 7+ varsayılanıyla üretilir: PBKDF2-HMAC-SHA512, 100.000 iterasyon, 16 byte salt, 32 byte alt anahtar.
 */
public final class IdentityPasswordHasher {

    /**
     * Doğrulama sonucu; v1'deki PasswordVerificationResult ile aynı anlamda.
     */
    public enum Result {
        FAILED,
        SUCCESS,
        SUCCESS_REHASH_NEEDED
    }

    private static final int ITERATIONS = 100_000;
    private static final int SALT_SIZE = 16;
    private static final int SUBKEY_SIZE = 32;
    private static final int PRF_SHA1 = 0;
    private static final int PRF_SHA256 = 1;
    private static final int PRF_SHA512 = 2;
    private static final SecureRandom RANDOM = new SecureRandom();

    /**
     * Şifreyi v1'in okuyabileceği V3 biçiminde hash'ler.
     *
     * @param password Açık şifre
     * @return Base64 hash
     */
    public String hash(String password) {
        byte[] salt = new byte[SALT_SIZE];
        RANDOM.nextBytes(salt);
        byte[] subkey = derive(PRF_SHA512, password, salt, ITERATIONS, SUBKEY_SIZE);

        ByteBuffer output = ByteBuffer.allocate(13 + SALT_SIZE + SUBKEY_SIZE);
        output.put((byte) 0x01).putInt(PRF_SHA512).putInt(ITERATIONS).putInt(SALT_SIZE).put(salt).put(subkey);

        return Base64.getEncoder().encodeToString(output.array());
    }

    /**
     * Şifreyi hash'le karşılaştırır.
     * Eski algoritma veya düşük iterasyonla üretilmiş hash doğruysa SUCCESS_REHASH_NEEDED döner; çağıran yeni hash'i kaydeder.
     *
     * @param hashedPassword DB'deki hash
     * @param password Girilen şifre
     * @return Sonuç
     */
    public Result verify(String hashedPassword, String password) {
        byte[] decoded;
        try {
            decoded = Base64.getDecoder().decode(hashedPassword);
        } catch (IllegalArgumentException ex) {
            return Result.FAILED;
        }

        if (decoded.length == 0) {
            return Result.FAILED;
        }

        try {
            if (decoded[0] == 0x00) {
                return verifyV2(decoded, password) ? Result.SUCCESS_REHASH_NEEDED : Result.FAILED;
            } else if (decoded[0] == 0x01) {
                return verifyV3(decoded, password);
            }
        } catch (RuntimeException ex) {
            return Result.FAILED;
        }

        return Result.FAILED;
    }

    /**
     * V2: 0x00 | salt[16] | alt anahtar[32], PBKDF2-HMAC-SHA1 1000 iterasyon.
     *
     * @param decoded Hash byte'ları
     * @param password Girilen şifre
     * @return Eşleşirse true
     */
    private static boolean verifyV2(byte[] decoded, String password) {
        if (decoded.length != 1 + SALT_SIZE + SUBKEY_SIZE) {
            return false;
        }

        byte[] salt = slice(decoded, 1, SALT_SIZE);
        byte[] expected = slice(decoded, 1 + SALT_SIZE, SUBKEY_SIZE);

        return MessageDigest.isEqual(expected, derive(PRF_SHA1, password, salt, 1000, SUBKEY_SIZE));
    }

    /**
     * V3: başlıktaki prf, iterasyon ve salt uzunluğuyla doğrular.
     *
     * @param decoded Hash byte'ları
     * @param password Girilen şifre
     * @return Sonuç
     */
    private static Result verifyV3(byte[] decoded, String password) {
        if (decoded.length < 13) {
            return Result.FAILED;
        }

        ByteBuffer header = ByteBuffer.wrap(decoded, 1, 12);
        int prf = header.getInt();
        int iterations = header.getInt();
        int saltLength = header.getInt();
        if (saltLength < 16 || 13 + saltLength > decoded.length) {
            return Result.FAILED;
        }

        int subkeyLength = decoded.length - 13 - saltLength;
        if (subkeyLength < 16) {
            return Result.FAILED;
        }

        byte[] salt = slice(decoded, 13, saltLength);
        byte[] expected = slice(decoded, 13 + saltLength, subkeyLength);
        if (!MessageDigest.isEqual(expected, derive(prf, password, salt, iterations, subkeyLength))) {
            return Result.FAILED;
        }

        return iterations < ITERATIONS || prf != PRF_SHA512 ? Result.SUCCESS_REHASH_NEEDED : Result.SUCCESS;
    }

    /**
     * PBKDF2 (şifre UTF-8 byte'ları, .NET ile aynı).
     *
     * @param prf 0 = SHA1, 1 = SHA256, 2 = SHA512
     * @param password Şifre
     * @param salt Salt
     * @param iterations Iterasyon sayısı
     * @param length Çıktı uzunluğu (byte)
     * @return Türetilmiş anahtar
     */
    private static byte[] derive(int prf, String password, byte[] salt, int iterations, int length) {
        String algorithm = switch (prf) {
            case PRF_SHA1 -> "PBKDF2WithHmacSHA1";
            case PRF_SHA256 -> "PBKDF2WithHmacSHA256";
            case PRF_SHA512 -> "PBKDF2WithHmacSHA512";
            default -> throw new IllegalArgumentException("Unknown PRF: " + prf);
        };

        try {
            PBEKeySpec spec = new PBEKeySpec(password.toCharArray(), salt, iterations, length * 8);

            return SecretKeyFactory.getInstance(algorithm).generateSecret(spec).getEncoded();
        } catch (GeneralSecurityException ex) {
            throw new IllegalStateException("PBKDF2 failed.", ex);
        }
    }

    /**
     * Dizinin bir parçasını kopyalar.
     *
     * @param source Kaynak
     * @param offset Başlangıç
     * @param length Uzunluk
     * @return Parça
     */
    private static byte[] slice(byte[] source, int offset, int length) {
        byte[] result = new byte[length];
        System.arraycopy(source, offset, result, 0, length);

        return result;
    }
}
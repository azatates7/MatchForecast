package com.matchforecast.backendv2.settings;

import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.SecureRandom;
import java.util.Base64;

import javax.crypto.Cipher;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/**
 * V1'deki AesGcmAppSettingsCrypto ile aynı biçimde AES-256-GCM şifreleme.
 * Şifreli metin = base64(nonce[12] + tag[16] + şifreli veri).
 * Java'nın Cipher sınıfı tag'i şifreli verinin sonunda bekler; bu yüzden çözmeden önce sıra değiştirilir.
 */
public final class AppSettingsCrypto {

    private static final int NONCE_SIZE = 12;
    private static final int TAG_SIZE = 16;
    private static final SecureRandom RANDOM = new SecureRandom();

    private final SecretKeySpec key;

    /**
     * Anahtar v1 ile aynı: AppSettings__EncryptionKey (32 byte'ın base64 hali).
     *
     * @param base64Key Base64 anahtar
     */
    public AppSettingsCrypto(String base64Key) {
        byte[] keyBytes;
        try {
            keyBytes = Base64.getDecoder().decode(base64Key);
        } catch (IllegalArgumentException ex) {
            throw new IllegalArgumentException("AppSettings__EncryptionKey is not valid base64.", ex);
        }

        if (keyBytes.length != 32) {
            throw new IllegalArgumentException("AppSettings__EncryptionKey must be 32 bytes (44 base64 characters).");
        }

        this.key = new SecretKeySpec(keyBytes, "AES");
    }

    /**
     * V1 biçimindeki şifreli değeri çözer.
     *
     * @param cipherText base64(nonce + tag + şifreli veri)
     * @return Açık metin
     */
    public String decrypt(String cipherText) {
        byte[] data = Base64.getDecoder().decode(cipherText);
        int encryptedLength = data.length - NONCE_SIZE - TAG_SIZE;
        if (encryptedLength < 0) {
            throw new IllegalArgumentException("Encrypted setting is too short.");
        }

        // V1: nonce | tag | veri => Java: veri | tag
        byte[] encryptedWithTag = new byte[encryptedLength + TAG_SIZE];
        System.arraycopy(data, NONCE_SIZE + TAG_SIZE, encryptedWithTag, 0, encryptedLength);
        System.arraycopy(data, NONCE_SIZE, encryptedWithTag, encryptedLength, TAG_SIZE);

        try {
            Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.DECRYPT_MODE, key, new GCMParameterSpec(TAG_SIZE * 8, data, 0, NONCE_SIZE));

            return new String(cipher.doFinal(encryptedWithTag), StandardCharsets.UTF_8);
        } catch (GeneralSecurityException ex) {
            throw new IllegalStateException("Encrypted setting could not be decrypted (wrong key or corrupted value).", ex);
        }
    }

    /**
     * Değeri v1'in okuyabileceği biçimde şifreler; her çağrıda yeni rastgele nonce kullanılır.
     *
     * @param plainText Açık metin
     * @return base64(nonce + tag + şifreli veri)
     */
    public String encrypt(String plainText) {
        byte[] nonce = new byte[NONCE_SIZE];
        RANDOM.nextBytes(nonce);

        try {
            Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.ENCRYPT_MODE, key, new GCMParameterSpec(TAG_SIZE * 8, nonce));
            byte[] encryptedWithTag = cipher.doFinal(plainText.getBytes(StandardCharsets.UTF_8));
            int encryptedLength = encryptedWithTag.length - TAG_SIZE;

            // Java: veri | tag => V1: nonce | tag | veri
            byte[] output = new byte[NONCE_SIZE + TAG_SIZE + encryptedLength];
            System.arraycopy(nonce, 0, output, 0, NONCE_SIZE);
            System.arraycopy(encryptedWithTag, encryptedLength, output, NONCE_SIZE, TAG_SIZE);
            System.arraycopy(encryptedWithTag, 0, output, NONCE_SIZE + TAG_SIZE, encryptedLength);

            return Base64.getEncoder().encodeToString(output);
        } catch (GeneralSecurityException ex) {
            throw new IllegalStateException("Setting could not be encrypted.", ex);
        }
    }
}
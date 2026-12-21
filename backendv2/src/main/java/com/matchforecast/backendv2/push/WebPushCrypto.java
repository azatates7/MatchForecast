package com.matchforecast.backendv2.push;

import java.io.ByteArrayOutputStream;
import java.math.BigInteger;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.security.AlgorithmParameters;
import java.security.GeneralSecurityException;
import java.security.KeyFactory;
import java.security.KeyPair;
import java.security.KeyPairGenerator;
import java.security.PrivateKey;
import java.security.PublicKey;
import java.security.SecureRandom;
import java.security.Signature;
import java.security.interfaces.ECPublicKey;
import java.security.spec.ECGenParameterSpec;
import java.security.spec.ECParameterSpec;
import java.security.spec.ECPoint;
import java.security.spec.ECPrivateKeySpec;
import java.security.spec.ECPublicKeySpec;
import java.util.Arrays;
import java.util.Base64;

import javax.crypto.Cipher;
import javax.crypto.KeyAgreement;
import javax.crypto.Mac;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/**
 * Web Push şifreleme ve VAPID imzası; yalnızca JDK'nın kriptografisiyle (ek paket yok). V1'deki WebPush paketinin yaptığı işin aynısı.
 * - İçerik: RFC 8291 (aes128gcm). Her bildirim için yeni geçici P-256 anahtarı ve 16 byte salt; tek kayıt, dolgu yok.
 * - Kimlik: RFC 8292 (VAPID). ES256 imzalı JWT (aud = push servisinin kökü, exp = 12 saat, sub = Push__Subject).
 * Anahtarlar v1 ile aynı biçimde base64url: açık anahtar 65 byte (sıkıştırılmamış nokta), gizli anahtar 32 byte.
 */
public final class WebPushCrypto {

    public static final int RECORD_SIZE = 4096;

    private static final SecureRandom RANDOM = new SecureRandom();
    private static final ECParameterSpec P256 = p256();

    private WebPushCrypto() {
    }

    /**
     * RFC 8291 ile şifreler: salt(16) + rs(4) + idlen(1) + geçici açık anahtar(65) + şifreli veri.
     *
     * @param payload Bildirim (JSON, UTF-8)
     * @param userAgentPublicKey Tarayıcının p256dh anahtarı (65 byte)
     * @param authSecret Tarayıcının auth değeri (16 byte)
     * @return İstek gövdesi
     */
    public static byte[] encrypt(byte[] payload, byte[] userAgentPublicKey, byte[] authSecret) {
        try {
            KeyPairGenerator generator = KeyPairGenerator.getInstance("EC");
            generator.initialize(new ECGenParameterSpec("secp256r1"), RANDOM);
            byte[] salt = new byte[16];
            RANDOM.nextBytes(salt);

            return encrypt(payload, userAgentPublicKey, authSecret, generator.generateKeyPair(), salt);
        } catch (GeneralSecurityException ex) {
            throw new IllegalStateException(ex);
        }
    }

    /**
     * Testlerde RFC 8291 Ek A'daki sabit anahtar ve salt ile aynı çıktıyı üretmek için.
     *
     * @param payload Bildirim
     * @param userAgentPublicKey Tarayıcının p256dh anahtarı
     * @param authSecret Tarayıcının auth değeri
     * @param applicationServerKeys Geçici anahtar çifti
     * @param salt 16 byte salt
     * @return İstek gövdesi
     */
    static byte[] encrypt(byte[] payload, byte[] userAgentPublicKey, byte[] authSecret, KeyPair applicationServerKeys, byte[] salt) {
        try {
            byte[] asPublic = encodePoint((ECPublicKey) applicationServerKeys.getPublic());
            KeyAgreement agreement = KeyAgreement.getInstance("ECDH");
            agreement.init(applicationServerKeys.getPrivate());
            agreement.doPhase(publicKey(userAgentPublicKey), true);
            byte[] ecdhSecret = agreement.generateSecret();

            byte[] prkKey = hmac(authSecret, ecdhSecret);
            byte[] keyInfo = concat("WebPush: info".getBytes(StandardCharsets.US_ASCII), new byte[] {0}, userAgentPublicKey, asPublic, new byte[] {1});
            byte[] ikm = hmac(prkKey, keyInfo);
            byte[] prk = hmac(salt, ikm);
            byte[] contentKey = Arrays.copyOf(hmac(prk, concat("Content-Encoding: aes128gcm".getBytes(StandardCharsets.US_ASCII), new byte[] {0, 1})), 16);
            byte[] nonce = Arrays.copyOf(hmac(prk, concat("Content-Encoding: nonce".getBytes(StandardCharsets.US_ASCII), new byte[] {0, 1})), 12);

            Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.ENCRYPT_MODE, new SecretKeySpec(contentKey, "AES"), new GCMParameterSpec(128, nonce));
            // Son (tek) kaydın sınırlayıcısı 0x02; dolgu yok.
            byte[] cipherText = cipher.doFinal(concat(payload, new byte[] {2}));

            ByteBuffer header = ByteBuffer.allocate(16 + 4 + 1 + asPublic.length);
            header.put(salt).putInt(RECORD_SIZE).put((byte) asPublic.length).put(asPublic);

            return concat(header.array(), cipherText);
        } catch (GeneralSecurityException ex) {
            throw new IllegalStateException(ex);
        }
    }

    /**
     * VAPID Authorization başlığı: "vapid t=JWT, k=açık anahtar".
     *
     * @param audience Push servisinin kökü (https://fcm.googleapis.com)
     * @param subject İletişim adresi (mailto: veya https:)
     * @param expiresAtEpochSeconds JWT bitişi
     * @param publicKey VAPID açık anahtarı (base64url)
     * @param privateKey VAPID gizli anahtarı (base64url)
     * @return Başlık değeri
     */
    public static String vapidAuthorization(String audience, String subject, long expiresAtEpochSeconds, String publicKey, String privateKey) {
        Base64.Encoder encoder = Base64.getUrlEncoder().withoutPadding();
        String header = encoder.encodeToString("{\"typ\":\"JWT\",\"alg\":\"ES256\"}".getBytes(StandardCharsets.UTF_8));
        String claims = encoder.encodeToString(("{\"aud\":\"" + json(audience) + "\",\"exp\":" + expiresAtEpochSeconds + ",\"sub\":\"" + json(subject) + "\"}")
            .getBytes(StandardCharsets.UTF_8));
        String signingInput = header + "." + claims;
        try {
            // P1363: imza JWS'nin beklediği R || S (64 byte) biçiminde; DER değil.
            Signature signature = Signature.getInstance("SHA256withECDSAinP1363Format");
            signature.initSign(privateKey(decode(privateKey)));
            signature.update(signingInput.getBytes(StandardCharsets.US_ASCII));

            return "vapid t=" + signingInput + "." + encoder.encodeToString(signature.sign()) + ", k=" + publicKey;
        } catch (GeneralSecurityException ex) {
            throw new IllegalStateException(ex);
        }
    }

    /**
     * @param value Base64url (dolgulu ya da dolgusuz) ya da standart base64
     * @return Byte dizisi
     */
    public static byte[] decode(String value) {
        String normalized = value.trim().replace('+', '-').replace('/', '_');
        while (normalized.endsWith("=")) {
            normalized = normalized.substring(0, normalized.length() - 1);
        }

        return Base64.getUrlDecoder().decode(normalized);
    }

    /**
     * @param point Sıkıştırılmamış P-256 noktası (0x04 + X + Y)
     * @return Açık anahtar
     * @throws GeneralSecurityException Nokta geçersizse
     */
    static PublicKey publicKey(byte[] point) throws GeneralSecurityException {
        if (point.length != 65 || point[0] != 4) {
            throw new GeneralSecurityException("Expected an uncompressed P-256 point.");
        }

        ECPoint ecPoint = new ECPoint(new BigInteger(1, Arrays.copyOfRange(point, 1, 33)), new BigInteger(1, Arrays.copyOfRange(point, 33, 65)));

        return KeyFactory.getInstance("EC").generatePublic(new ECPublicKeySpec(ecPoint, P256));
    }

    /**
     * @param scalar 32 byte gizli değer
     * @return Gizli anahtar
     * @throws GeneralSecurityException Değer geçersizse
     */
    static PrivateKey privateKey(byte[] scalar) throws GeneralSecurityException {
        return KeyFactory.getInstance("EC").generatePrivate(new ECPrivateKeySpec(new BigInteger(1, scalar), P256));
    }

    /**
     * @param key Açık anahtar
     * @return Sıkıştırılmamış nokta (65 byte)
     */
    static byte[] encodePoint(ECPublicKey key) {
        byte[] point = new byte[65];
        point[0] = 4;
        copyFixed(key.getW().getAffineX(), point, 1);
        copyFixed(key.getW().getAffineY(), point, 33);

        return point;
    }

    private static void copyFixed(BigInteger value, byte[] target, int offset) {
        byte[] bytes = value.toByteArray();
        int length = Math.min(bytes.length, 32);
        System.arraycopy(bytes, bytes.length - length, target, offset + 32 - length, length);
    }

    private static byte[] hmac(byte[] key, byte[] data) throws GeneralSecurityException {
        Mac mac = Mac.getInstance("HmacSHA256");
        mac.init(new SecretKeySpec(key, "HmacSHA256"));

        return mac.doFinal(data);
    }

    private static byte[] concat(byte[]... parts) {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        for (byte[] part : parts) {
            out.writeBytes(part);
        }

        return out.toByteArray();
    }

    private static String json(String value) {
        return value.replace("\\", "\\\\").replace("\"", "\\\"");
    }

    private static ECParameterSpec p256() {
        try {
            AlgorithmParameters parameters = AlgorithmParameters.getInstance("EC");
            parameters.init(new ECGenParameterSpec("secp256r1"));

            return parameters.getParameterSpec(ECParameterSpec.class);
        } catch (GeneralSecurityException ex) {
            throw new IllegalStateException(ex);
        }
    }
}
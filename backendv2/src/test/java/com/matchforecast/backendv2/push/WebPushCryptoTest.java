package com.matchforecast.backendv2.push;

import static org.assertj.core.api.Assertions.assertThat;

import java.nio.charset.StandardCharsets;
import java.security.KeyPair;
import java.security.KeyPairGenerator;
import java.security.Signature;
import java.security.interfaces.ECPrivateKey;
import java.security.interfaces.ECPublicKey;
import java.security.spec.ECGenParameterSpec;
import java.util.Base64;

import org.junit.jupiter.api.Test;

/**
 * Web Push şifrelemesi RFC 8291 Ek A'daki örnekle birebir aynı çıktıyı üretmeli; VAPID imzası açık anahtarla doğrulanmalı.
 */
class WebPushCryptoTest {

    @Test
    void matchesRfc8291Example() throws Exception {
        byte[] userAgentPublic = WebPushCrypto.decode("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4");
        byte[] serverPrivate = WebPushCrypto.decode("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw");
        byte[] serverPublic = WebPushCrypto.decode("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        KeyPair server = new KeyPair(WebPushCrypto.publicKey(serverPublic), WebPushCrypto.privateKey(serverPrivate));

        byte[] body = WebPushCrypto.encrypt("When I grow up, I want to be a watermelon".getBytes(StandardCharsets.US_ASCII), userAgentPublic,
            WebPushCrypto.decode("BTBZMqHH6r4Tts7J_aSIgg"), server, WebPushCrypto.decode("DGv6ra1nlYgDCS1FRnbzlw"));

        assertThat(Base64.getUrlEncoder().withoutPadding().encodeToString(body)).isEqualTo(
            "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN");
    }

    @Test
    void vapidSignatureVerifiesWithPublicKey() throws Exception {
        KeyPairGenerator generator = KeyPairGenerator.getInstance("EC");
        generator.initialize(new ECGenParameterSpec("secp256r1"));
        KeyPair keys = generator.generateKeyPair();
        Base64.Encoder encoder = Base64.getUrlEncoder().withoutPadding();
        String publicKey = encoder.encodeToString(WebPushCrypto.encodePoint((ECPublicKey) keys.getPublic()));
        byte[] scalar = ((ECPrivateKey) keys.getPrivate()).getS().toByteArray();
        byte[] scalar32 = new byte[32];
        int length = Math.min(32, scalar.length);
        System.arraycopy(scalar, scalar.length - length, scalar32, 32 - length, length);

        String header = WebPushCrypto.vapidAuthorization("https://fcm.googleapis.com", "mailto:info@matchforecast.online", 1_800_000_000L,
            publicKey, encoder.encodeToString(scalar32));

        assertThat(header).startsWith("vapid t=").endsWith(", k=" + publicKey);
        String[] jwt = header.substring("vapid t=".length(), header.indexOf(", k=")).split("\\.");
        assertThat(new String(Base64.getUrlDecoder().decode(jwt[1]), StandardCharsets.UTF_8))
            .isEqualTo("{\"aud\":\"https://fcm.googleapis.com\",\"exp\":1800000000,\"sub\":\"mailto:info@matchforecast.online\"}");
        Signature verifier = Signature.getInstance("SHA256withECDSAinP1363Format");
        verifier.initVerify(WebPushCrypto.publicKey(WebPushCrypto.decode(publicKey)));
        verifier.update((jwt[0] + "." + jwt[1]).getBytes(StandardCharsets.US_ASCII));
        assertThat(verifier.verify(Base64.getUrlDecoder().decode(jwt[2]))).isTrue();
    }

    @Test
    void onlyKnownPushServicesAreAccepted() {
        assertThat(PushNotifier.isValid("https://fcm.googleapis.com/fcm/send/abc", "key", "auth")).isTrue();
        assertThat(PushNotifier.isValid("https://updates.push.services.mozilla.com/wpush/v2/abc", "key", "auth")).isTrue();
        assertThat(PushNotifier.isValid("https://web.push.apple.com/abc", "key", "auth")).isTrue();
        assertThat(PushNotifier.isValid("http://fcm.googleapis.com/abc", "key", "auth")).isFalse();
        assertThat(PushNotifier.isValid("https://fcm.googleapis.com:8443/abc", "key", "auth")).isFalse();
        assertThat(PushNotifier.isValid("https://internal.example.com/abc", "key", "auth")).isFalse();
        assertThat(PushNotifier.isValid("https://evilgoogleapis.com/abc", "key", "auth")).isFalse();
        assertThat(PushNotifier.isValid("https://fcm.googleapis.com/abc", "", "auth")).isFalse();
    }
}
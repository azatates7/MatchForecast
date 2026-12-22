package com.matchforecast.backendv2.security;

import static org.assertj.core.api.Assertions.assertThat;

import com.matchforecast.backendv2.security.IdentityPasswordHasher.Result;
import org.junit.jupiter.api.Test;

/**
 * ASP.NET Core Identity hash biçimiyle uyumu sınar.
 * Sabit vektörler standart PBKDF2 ile Identity biçiminde üretildi (salt 0..15, şifre "Şifre123!").
 */
class IdentityPasswordHasherTest {

    private static final String PASSWORD = "Şifre123!";
    // V3, HMAC-SHA512, 100.000 iterasyon (.NET 7+ varsayılanı, v1'in bugün ürettiği biçim)
    private static final String V3_SHA512 = "AQAAAAIAAYagAAAAEAABAgMEBQYHCAkKCwwNDg9fSMIcJvelQn3TJVwuvgc2UJtChxI0OehmH61UsT/cnA==";
    // V3, HMAC-SHA256, 10.000 iterasyon (.NET 6 ve öncesi)
    private static final String V3_SHA256 = "AQAAAAEAACcQAAAAEAABAgMEBQYHCAkKCwwNDg8mti+YpBGQzqT9ThEV73JzTajmtoVAIn5fneECCK7dCQ==";
    // V2, HMAC-SHA1, 1000 iterasyon
    private static final String V2 = "AAABAgMEBQYHCAkKCwwNDg/EvzkLT/huj1hgoW04ifWftU3DurTldFKaY1TMJN+6Yw==";

    private final IdentityPasswordHasher hasher = new IdentityPasswordHasher();

    @Test
    void verifiesCurrentV1Hash() {
        assertThat(hasher.verify(V3_SHA512, PASSWORD)).isEqualTo(Result.SUCCESS);
        assertThat(hasher.verify(V3_SHA512, "yanlış")).isEqualTo(Result.FAILED);
    }

    @Test
    void olderHashesAskForRehash() {
        assertThat(hasher.verify(V3_SHA256, PASSWORD)).isEqualTo(Result.SUCCESS_REHASH_NEEDED);
        assertThat(hasher.verify(V2, PASSWORD)).isEqualTo(Result.SUCCESS_REHASH_NEEDED);
    }

    @Test
    void newHashUsesCurrentV1Format() {
        String hash = hasher.hash(PASSWORD);

        // 1 + 12 başlık + 16 salt + 32 alt anahtar = 61 byte => 84 base64 karakter; ilk byte 0x01 => "AQAAAAI" (SHA512)
        assertThat(hash).hasSize(84).startsWith("AQAAAAIAAYag");
        assertThat(hasher.verify(hash, PASSWORD)).isEqualTo(Result.SUCCESS);
    }

    @Test
    void invalidHashFailsWithoutException() {
        assertThat(hasher.verify("not base64!!", PASSWORD)).isEqualTo(Result.FAILED);
        assertThat(hasher.verify("", PASSWORD)).isEqualTo(Result.FAILED);
    }
}
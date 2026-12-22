package com.matchforecast.backendv2.models.response.auth;

import java.time.Instant;

/**
 * Giriş ikinci adımı için verilen challenge.
 *
 * @param twoFactorRequired Her zaman true (frontend bu alana bakar)
 * @param twoFactorToken İmzalı token
 * @param expiresAt Bitiş zamanı
 * @param expiresInSeconds Aynı süre; ekran geri sayımı bununla kurar, cihazın saati yanlış olsa da süre doğru işler
 */
public record TwoFactorChallengeResponse(boolean twoFactorRequired, String twoFactorToken, Instant expiresAt, int expiresInSeconds) {
}

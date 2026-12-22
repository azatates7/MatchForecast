package com.matchforecast.backendv2.models.response.auth;

/**
 * V1'deki AuthConfigResponse.
 *
 * @param googleClientId Google Client ID; kapalıysa null
 * @param guestLoginEnabled Misafir girişi açık mı
 * @param defaultLang Dil seçilmemişse açılacak dil ("tr", "de", "en"); ülke bilinmiyorsa null (tarayıcı dili)
 * @param guestLeague Misafirin görebileceği lig ("Ülke / Lig")
 */
public record AuthConfigResponse(String googleClientId, boolean guestLoginEnabled, String defaultLang, String guestLeague) {
}

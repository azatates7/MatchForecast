package com.matchforecast.backendv2.models.response.account;

import java.time.OffsetDateTime;
import java.util.List;

/**
 * V1'deki MeResponse.
 *
 * @param userName Kullanıcı adı (token)
 * @param displayName Görünen ad
 * @param roles Roller (token)
 * @param permissions Etkin yetkiler (token; yenilenince güncellenir)
 * @param email E-posta; misafirde ve e-postası olmayan hesapta null
 * @param twoFactorRequired Admin ama 2FA kapalı: yönetim yetkileri 2FA açılana kadar verilmez
 * @param guestLeague Misafirin görebileceği lig ("Turkey / Süper Lig"); misafir değilse null
 * @param createdAt Hesabın açılışı; misafirde null
 * @param hasPassword Şifresi var mı (yoksa yalnızca Google ile giriş; "Şifreyi değiştir" mevcut şifre sormaz)
 */
public record MeResponse(String userName, String displayName, List<String> roles, List<String> permissions, String email, boolean twoFactorRequired,
                         String guestLeague, OffsetDateTime createdAt, boolean hasPassword) {
}

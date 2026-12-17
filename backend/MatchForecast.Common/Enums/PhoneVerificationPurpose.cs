namespace MatchForecast.Common.Enums;

/*
 * SMS doğrulama kodunun amacı (phone_verifications.purpose). Değer adıyla ("Change", "Recovery") tutulur; yeni amaç eklenirse sona, yeni numarayla eklenir.
 */
public enum PhoneVerificationPurpose
{
    // Yönetici kendi telefonunu ilk kez ekliyor ya da değiştiriyor: kod yeni numaraya gider, doğrulanınca users.telephone güncellenir.
    Change = 1,

    // Şifre kurtarma: kod kayıtlı (doğrulanmış) numaraya gider, doğrulanınca şifre sıfırlama token'ı verilir.
    Recovery = 2
}
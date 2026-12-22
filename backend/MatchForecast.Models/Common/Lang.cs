using System.Globalization;

namespace MatchForecast.Models.Common;

/*
 * İstek diline göre metin seçimi. API'de RequestLocalization, Accept-Language başlığından CurrentUICulture'ı ayarlar (desteklenen: tr, en, de; varsayılan tr). Kullanıcıya dönen hata mesajları T("Türkçe", "English", "Deutsch") ile yazılır; Almancası verilmeyen metin İngilizce döner.
 * İstek dışındaki işlerde Program.cs'teki DefaultThreadCurrentUICulture (tr) geçerlidir.
 */
public static class Lang
{
    // İstek dili: "tr", "en" veya "de".
    public static string Code => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is var code && code is "en" or "de" ? code : "tr";

    public static string T(string tr, string en, string? de = null) => Code switch
    {
        "de" => de ?? en,
        "en" => en,
        _ => tr,
    };
}

// DataAnnotations mesajları için (ErrorMessageResourceType + ErrorMessageResourceName); her okunuşta istek diline göre döner.
public static class ValidationMessages
{
    public static string UserNameFormat => Lang.T(
        "Kullanıcı adı 3-50 karakter olmalı; yalnızca harf, rakam, '.', '_' ve '-' içerebilir.",
        "User name must be 3-50 characters and may contain only letters, digits, '.', '_' and '-'.",
        "Der Benutzername muss 3-50 Zeichen lang sein und darf nur Buchstaben, Ziffern, '.', '_' und '-' enthalten.");

    public static string PermissionKeyFormat => Lang.T(
        "Yetki anahtarı 'alan.işlem' biçiminde olmalı (ör. reports.view); yalnızca harf, rakam ve '-' içeren, noktayla ayrılmış en az iki parça.",
        "Permission key must look like 'area.action' (e.g. reports.view): at least two dot-separated parts of letters, digits and '-'.");
}
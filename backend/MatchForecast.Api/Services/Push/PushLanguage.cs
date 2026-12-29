namespace MatchForecast.Api.Services.Push;

/// <summary>
/// Bildirim metninin dili: aboneliğin dili ("tr", "en" ya da "de"). İstek dilinden bağımsızdır, çünkü bildirimi arka plan işi gönderir.
/// </summary>
public static class PushLanguage
{
    /// <summary>
    /// Tarayıcıdan gelen dili kayıtta tutulan üç dilden birine çevirir.
    /// </summary>
    /// <param name="language">Tarayıcıdan gelen dil (ör. "de-DE").</param>
    /// <returns>"en", "de" ya da varsayılan olarak "tr".</returns>
    public static string Normalize(string? language) =>
        Is(language, "en") ? "en" : Is(language, "de") ? "de" : "tr";

    /// <summary>
    /// Metni abonelik dilinde seçer.
    /// </summary>
    /// <param name="language">Abonelik dili.</param>
    /// <param name="tr">Türkçe metin.</param>
    /// <param name="en">İngilizce metin.</param>
    /// <param name="de">Almanca metin.</param>
    /// <returns>Dile uygun metin.</returns>
    public static string T(string language, string tr, string en, string de) =>
        Normalize(language) switch { "en" => en, "de" => de, _ => tr };

    private static bool Is(string? language, string code) => language?.StartsWith(code, StringComparison.OrdinalIgnoreCase) == true;
}

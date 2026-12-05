using System.Globalization;
using System.Runtime.CompilerServices;

namespace MatchForecast.Tests;

/*
 * Testler makinenin dilinden bağımsız çalışsın: kullanıcıya dönen mesajlar Lang.T ile CurrentUICulture'a göre seçilir ve
 * testler Türkçe metni doğrular. Geliştirici makinesi İngilizceyse (ör. en-US) bu testler "Second-half analysis …" gibi
 * İngilizce metin alıp kırılıyordu. Uygulamadaki gibi varsayılan dil Türkçe yapılır (Program.cs:
 * DefaultThreadCurrentUICulture = tr). Dili açıkça değiştiren testler (Accept-Language, CurrentUICulture = "en") etkilenmez.
 */
internal static class TestCulture
{
    [ModuleInitializer]
    internal static void UseTurkish()
    {
        // Yalnızca arayüz dili (UICulture): sayı / tarih biçimi (CurrentCulture) makinedeki gibi kalır.
        var tr = CultureInfo.GetCultureInfo("tr");
        CultureInfo.DefaultThreadCurrentUICulture = tr;
        CultureInfo.CurrentUICulture = tr;
    }
}
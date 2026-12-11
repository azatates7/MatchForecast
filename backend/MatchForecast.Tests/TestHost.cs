using System.Runtime.CompilerServices;

namespace MatchForecast.Tests;

/*
 * Her WebApplicationFactory, appsettings*.json için bir dosya izleyici (inotify) açar.
 * Yüzlerce entegrasyon testi art arda çalışınca Linux'taki varsayılan sınır (128 inotify örneği) doluyor ve testler
 * "The configured user limit (128) on the number of inotify instances has been reached" hatasıyla kırılıyordu.
 * Testlerde ayar dosyası çalışırken değişmediği için izleme kapatılır; uygulamanın kendisi etkilenmez.
 */
internal static class TestHost
{
    [ModuleInitializer]
    internal static void DisableConfigReload()
    {
        Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
    }
}
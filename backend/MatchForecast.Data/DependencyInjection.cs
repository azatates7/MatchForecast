using MatchForecast.Data.Configuration;
using MatchForecast.Data.Security;
using Microsoft.Extensions.DependencyInjection;

namespace MatchForecast.Data;

/*
 * Data katmanının servis kayıtları (Program.cs: builder.Services.AddData(...)).
 * - AppDbContext: Supabase (PostgreSQL). Connection string repoda değil; user-secrets / env: ConnectionStrings:Supabase.
 *   Testler Npgsql kaydını kaldırıp bellek içi sağlayıcı ekler (TestAuth.WithTestJwt); bu kayıt aynı kalır.
 * - IAppSettingsCrypto: DatabaseSettings.LoadAsync'in ürettiği şifreleyici (app_settings değerleri). Ayarlar DB'den
 *   yüklenmediyse (bağlantı veya AppSettings:EncryptionKey eksik) yalnızca kullanıldığında hata verir.
 */
public static class DependencyInjection
{
    public static IServiceCollection AddData(this IServiceCollection services, string? connectionString, IAppSettingsCrypto? settingsCrypto)
    {
        services.AddSingleton<IAppSettingsCrypto>(_ => settingsCrypto
            ?? throw new InvalidOperationException("Ayarlar veritabanından yüklenmedi (bağlantı veya AppSettings:EncryptionKey eksik)."));

        services.AddDbContext<AppDbContext>(o => AppDbContext.UseDatabase(o, connectionString));

        return services;
    }
}
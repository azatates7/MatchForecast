using MatchForecast.Api.Services.Settings;
using MatchForecast.Data;
using MatchForecast.Infrastructure;
using MatchForecast.Infrastructure.Redis;

namespace MatchForecast.Api.Services.Fixtures;

/*
 * Fikstür dosyasını elle oluşturma: dotnet run --project backend/MatchForecast.Api -- --update-fixtures Uygulama başlatılmaz: web sunucusu, zamanlanmış işler, migration ve seed çalışmaz; ayarlar veritabanından yalnızca okunur, e-posta gönderilmez.
 */
public static class FixtureCalendarCommand
{
    public const string Argument = "--update-fixtures";

    /// <summary>
    /// Dosyayı bir kez yeniler.
    /// </summary>
    /// <param name="builder">Uygulama kurucusu (yapılandırma ve kayıtlar için).</param>
    /// <param name="logger">Açılış logger'ı.</param>
    /// <returns>Çıkış kodu: hiçbir gün alınamadıysa 1.</returns>
    public static async Task<int> RunAsync(WebApplicationBuilder builder, NLog.Logger logger)
    {
        var crypto = await DatabaseSettings.LoadAsync(builder, logger, readOnly: true);
        builder.Configuration.AddInMemoryCollection([new("Smtp:Enabled", "false")]);
        builder.Services.AddData(builder.Configuration.GetConnectionString("Supabase"), crypto);
        builder.Services.AddInfrastructure(builder.Configuration);
        // Kalan kota ilk cevaptan öğrenilir ve bellekte tutulur: Redis kapalıyken de kota sınırı çalışır, ortak önbelleğe yazılmaz.
        builder.Services.AddSingleton<IRedisCacheService, InMemoryRedisCacheService>();
        builder.Services.AddFixtureCalendar(builder.Configuration);

        await using var app = builder.Build();
        using var scope = app.Services.CreateScope();
        var calendar = await scope.ServiceProvider.GetRequiredService<FixtureCalendarUpdater>().UpdateAsync(CancellationToken.None);
        if (calendar is null)
            return 1;

        Console.WriteLine($"{calendar.Matches.Count} maç yazıldı ({calendar.From:dd.MM.yyyy} - {calendar.To:dd.MM.yyyy}, alınamayan gün: {calendar.MissingDays.Count}): " +
                          app.Services.GetRequiredService<FixtureCalendarStore>().FilePath);

        return 0;
    }
}

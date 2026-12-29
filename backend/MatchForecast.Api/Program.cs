using Hangfire;
using MatchForecast.Api;
using MatchForecast.Api.Observability;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Fixtures;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Api.Services.Health;
using MatchForecast.Api.Services.Security;
using MatchForecast.Api.Services.Settings;
using MatchForecast.Data;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure;
using MatchForecast.Infrastructure.Links;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Logger.Extensions;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NLog;
using NLog.Web;
using Scalar.AspNetCore;

var logger = LogManager.Setup().LoadConfigurationFromAppSettings().GetCurrentClassLogger();
logger.Debug("Initializing MatchForecast API host...");

try
{
    var builder = WebApplication.CreateBuilder(args);

    // Setup NLog as logging provider
    builder.Logging.ClearProviders();
    builder.Host.UseNLog();

    // Yalnızca fikstür dosyasını yenileyip çıkar; uygulama başlamaz.
    if (args.Contains(FixtureCalendarCommand.Argument))
    {
        Environment.ExitCode = await FixtureCalendarCommand.RunAsync(builder, logger);

        return;
    }

    // OpenTelemetry (izler, metrikler, uyarı / hata logları => Grafana Cloud). OTEL_EXPORTER_OTLP_ENDPOINT yoksa hiçbir şey eklenmez.
    builder.AddTelemetry();

    /*
     * Ayarlar veritabanından (app_settings) yüklenir; servis kayıtlarından ÖNCE olmalı ki aşağıdaki bütün builder.Configuration okumaları ve IOptions bağlamaları DB değerlerini görsün. Migration da burada uygulanır.
     * Ortamdan yalnızca ConnectionStrings:Supabase ve AppSettings:EncryptionKey okunur (bkz. DatabaseSettings).
     */
    var settingsCrypto = await DatabaseSettings.LoadAsync(builder, logger);
    DatabaseSettings.ApplyJobSwitches(builder.Configuration);

    /*
     * Katman bazlı kayıtlar: her proje kendi DependencyInjection.cs dosyasında (Data: AddData, Infrastructure: AddInfrastructure).
     * - AddData: AppDbContext (Supabase) ve app_settings şifreleyicisi (AppSettingsController'daki güncelleme için).
     * - AddInfrastructure: API-Football, AI sağlayıcısı, SMTP, Redis, Kafka üreticisi, hava, hakem fotoğrafı, Transfermarkt.
     * Ayarlar yukarıda DB'den yüklendiği için bu çağrılar onları görür.
     */
    builder.Services.AddData(builder.Configuration.GetConnectionString("Supabase"), settingsCrypto);
    builder.Services.AddInfrastructure(builder.Configuration);

    // Api katmanı: güvenlik, web, tahmin, işler, arka plan servisleri ve rate limiting (DependencyInjection.cs).
    builder.Services.AddApi(builder.Configuration, builder.Environment);

    // AddApi'deki Hangfire kaydıyla aynı değer: açılıştaki zamanlama kararı kayıtla tutarlı kalsın (Build'den önce okunur).
    var dailyForecast = builder.Configuration.GetSection(DailyForecastOptions.Section).Get<DailyForecastOptions>() ?? new DailyForecastOptions();

    var app = builder.Build();

    // Bekleyen migration'ları uygular; ardından seed (AppDbContext.OnConfiguring => UseAsyncSeeding) çalışır.
    // Connection string yoksa (ör. CI'daki testler) atlanır. DB'ye ulaşılamazsa uygulama açılmaz (fail-fast).
    if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("Supabase")))
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Migration ve seed açılışta DatabaseSettings.LoadAsync içinde uygulandı.
        // Testler DbContext'i bellek içi sağlayıcıyla değiştirir; admin oluşturma yalnızca gerçek veritabanında çalışır.
        if (db.Database.IsRelational())
        {
            // Admin rolünde kullanıcı yoksa Admin:* ayarlarından ilk admini oluşturur.
            await AdminUserBootstrapper.EnsureAdminAsync(
                db, scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>(), app.Configuration, app.Logger);

            // Guest:* ayarları doluysa misafir kullanıcısını (yalnızca Guest rolüyle) bir kez oluşturur.
            await GuestUserBootstrapper.EnsureGuestAsync(
                db, scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>(), app.Configuration, app.Logger);
        }
    }

    // Doküman /openapi/v1.json, arayüz /scalar. Endpoint oldukları için fallback policy'ye takılmasınlar.
    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi().AllowAnonymous();
        app.MapScalarApiReference().AllowAnonymous(); // Başlık OpenAPI dokümanından (BearerSecurityTransformer) gelir.
    }

    // Zamanlama: DailyForecast:Times (panelden yönetilir) veya eski DailyForecast:Cron; ayrıntılar DailyForecastSchedule'da.
    if (dailyForecast.Enabled)
    {
        var recurring = app.Services.GetRequiredService<IRecurringJobManager>();
        DailyForecastSchedule.Register(recurring, app.Services.GetRequiredService<JobStorage>(), dailyForecast);
        // Maç öncesi yenileme (Forecast:PreMatchRefresh); 5 dakikada bir tarar.
        PreMatchRefreshJob.Register(recurring, app.Services.GetRequiredService<IOptions<ForecastOptions>>().Value);
        // İkinci yarı analizi zamanlanmaz; admin panelinden elle başlatılır (JobsController). Eski kayıt varsa silinir.
        recurring.RemoveIfExists(HalfTimeAnalysisJob.JobId);

        // Transfermarkt eşleştirmesi hiç içe aktarılmadıysa ya da eski biçimdeyse (kulüp ad anahtarı yok) açılışta kuyruğa alınır; sonrasında elle (POST api/admin/links/transfermarkt/import).
        if (app.Services.GetRequiredService<IOptions<TransfermarktOptions>>().Value.ImportOnStartup)
        {
            try
            {
                using var scope = app.Services.CreateScope();
                if (!await scope.ServiceProvider.GetRequiredService<AppDbContext>().TransfermarktLinks
                        .AnyAsync(x => x.Kind == TransfermarktLinkKinds.Team && x.NameKey != ""))
                    app.Services.GetRequiredService<IBackgroundJobClient>().Enqueue<TransfermarktImportJob>(j => j.RunAsync(CancellationToken.None));
            }
            catch (Exception ex)
            {
                app.Logger.LogWarning(ex, "Transfermarkt links could not be checked at startup (migration AddTransfermarktLinks applied?).");
            }
        }
    }

    app.UseCors();

    // Exception middleware'den önce: hata mesajları da istek dilinde dönsün.
    app.UseRequestLocalization();

    // Middlewares from MatchForecast.Logger project
    app.UseMatchForecastExceptionHandling();
    app.UseMatchForecastLogging();

    // Logging'den sonra: 401 dönen istekler de loglanır.
    app.UseAuthentication();
    app.UseAuthorization();

    /*
     * Authorization'dan sonra: token'sız DELETE /api/cache istekleri önce 401 alır ve saatlik 2 hakkı tüketemez.
     * Token endpoint'i anonim olduğu için bu sıra onu etkilemez.
     */
    app.UseRateLimiter();

    app.MapControllers();

    // Liveness: süreç ayakta ve istek alıyor mu ? Bağımlılıklara bakmaz (DB düştü diye container yeniden başlatılmasın).
    app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();

    // Readiness: veritabanı ve Redis'e ulaşılıyor mu ? DB yoksa 503, Redis yoksa 200 + "Degraded".
    app.MapHealthChecks("/healthz/ready", new HealthCheckOptions
    {
        Predicate = check => check.Tags.Contains("ready"),
        ResponseWriter = HealthResponseWriter.WriteAsync
    }).AllowAnonymous();

    app.Run();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    logger.Fatal(ex, "Stopped program because of exception");
    throw;
}
catch (Exception ex)
{
    logger.Error(ex, "Stopped program because of exception during startup");
    throw;
}
finally
{
    LogManager.Shutdown();
}

public partial class Program { }
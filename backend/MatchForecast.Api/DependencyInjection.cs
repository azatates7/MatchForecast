using System.Globalization;
using System.Text;
using Hangfire;
using Hangfire.PostgreSql;
using MatchForecast.Api.Filter;
using MatchForecast.Api.Observability;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Api.Services.Accuracy;
using MatchForecast.Api.Services.Ask;
using MatchForecast.Api.Services.Fixtures;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Api.Services.Health;
using MatchForecast.Api.Services.Kafka;
using MatchForecast.Api.Services.Messaging;
using MatchForecast.Api.Services.RabbitMq;
using MatchForecast.Api.Services.Locks;
using MatchForecast.Api.Services.Matches;
using MatchForecast.Api.Services.Push;
using MatchForecast.Api.Services.RateLimiting;
using MatchForecast.Api.Services.Referees;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Http;
using MatchForecast.Infrastructure.Kafka;
using MatchForecast.Infrastructure.RabbitMq;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace MatchForecast.Api;

/*
 * Api katmanının servis kayıtları (Program.cs: builder.Services.AddApi(builder.Configuration, builder.Environment)).
 * Data ve Infrastructure kayıtlarından (AddData, AddInfrastructure) SONRA çağrılır; onların servislerini kullanır.
 * Bölümler: güvenlik, web (controller, OpenAPI, sağlık, dil, CORS), tahmin, zamanlanmış işler (Hangfire), arka plan servisleri ve rate limiting (RateLimitingRegistration). Middleware sırası ve açılış işleri Program.cs'te kalır.
 */
public static class DependencyInjection
{
    public static IServiceCollection AddApi(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        AddSecurity(services, configuration);
        AddWeb(services, configuration);
        AddForecasting(services, configuration);
        AddJobs(services, configuration, environment);
        AddBackgroundWorkers(services, configuration);
        services.AddApiRateLimiting(configuration);

        return services;
    }

    private static void AddSecurity(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AuthOptions>()
            .Bind(configuration.GetSection(AuthOptions.Section))
            .Validate(o => Uri.TryCreate(o.PasswordResetUrl, UriKind.Absolute, out _), "Auth:PasswordResetUrl mutlak bir adres olmalı.")
            .Validate(o => o.PasswordResetTokenMinutes > 0, "Auth:PasswordResetTokenMinutes 0'dan büyük olmalı.")
            .ValidateOnStart();
        services.AddSingleton<GoogleIdTokenValidator>();

        // JWT ayarları: eksik/kısa SecretKey ile uygulama hiç ayağa kalkmasın (ilk istekte değil, startup'ta hata).
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.Section))
            .Validate(o => Encoding.UTF8.GetByteCount(o.SecretKey) >= 32, "Jwt:SecretKey en az 32 byte olmalı (HS256).")
            .Validate(o => !JwtOptions.IsLeakedKey(o.SecretKey),
                "Jwt:SecretKey git geçmişinde açık metin olarak duran eski bir anahtar; yeni bir anahtar üretip app_settings / user-secrets / .env'de değiştirin.")
            .Validate(o => o.ExpiryMinutes > 0 && o.RefreshTokenExpiryDays > 0, "Jwt:ExpiryMinutes ve Jwt:RefreshTokenExpiryDays 0'dan büyük olmalı.")
            .ValidateOnStart();
        services.AddSingleton<JwtTokenService>();

        // Şifreler PBKDF2 (HMAC-SHA512, 100.000 iterasyon, tuzlu) ile hash'lenir. ASP.NET Core'un içinde; ek paket gerekmez.
        services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
        services.AddScoped<AuthService>();
        services.AddScoped<TwoFactorService>();
        services.AddScoped<PhoneVerificationService>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        // JwtBearer ayarları IOptions<JwtOptions> üzerinden lazy kurulur (HttpClient kayıtlarındaki gibi); testlerde override edilebilir.
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwt) =>
            {
                var o = jwt.Value;
                // Claim adları token'daki gibi kalsın ("role" -> uzun Microsoft URI'sine çevrilmesin); Name/Role bu adlardan okunur.
                bearer.MapInboundClaims = false;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    NameClaimType = JwtTokenService.NameClaimType,
                    RoleClaimType = JwtTokenService.RoleClaimType,
                    ValidateIssuer = true,
                    ValidIssuer = o.Issuer,
                    ValidateAudience = true,
                    ValidAudience = o.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = JwtTokenService.CreateSigningKey(o.SecretKey),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30) // Varsayılan 5 dk; süresi dolan token'ın 5 dk daha geçerli kalmaması için.
                };
            });

        // Fallback policy: [AllowAnonymous] olmayan TÜM endpoint'ler token ister. Yeni controller'lar varsayılan olarak korunur.
        services.AddAuthorization(o =>
        {
            o.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
            o.AddPolicy(GuestAccess.NotGuestPolicy, p => p
                .RequireAuthenticatedUser()
                .RequireAssertion(c => !GuestAccess.IsGuest(c.User)));
        });
        // [RequirePermission(...)] => "perm:{anahtar}" policy'leri çalışma anında üretilir (PermissionAuthorization.cs).
        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        services.AddScoped<PermissionResolver>();
        services.AddScoped<AdminGuard>();
    }

    private static void AddWeb(IServiceCollection services, IConfiguration configuration)
    {
        services.AddProblemDetails();

        /*
         * Sağlık kontrolleri (ek paket gerekmez). "ready" etiketliler /healthz/ready'de çalışır. Zaman aşımı kısa tutulur:
         * Supabase duraklatılmışsa bağlantı denemesi uzun sürebilir, sağlık isteği askıda kalmasın.
         */
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"], timeout: TimeSpan.FromSeconds(5))
            .AddCheck<RedisHealthCheck>("redis", tags: ["ready"], timeout: TimeSpan.FromSeconds(3));

        // Controllers klasöründeki [ApiController] sınıfları otomatik keşfedilir; yeni endpoint için Program.cs'e dokunmaya gerek yok.
        services.AddControllers();

        /*
         * i18n: Accept-Language başlığına göre CurrentUICulture ayarlanır (tr, en veya de; desteklenmeyen/eksikse tr).
         * Kullanıcıya dönen mesajlar Lang.T("...", "...") ile seçilir. Yalnızca UI kültürü değişir; sayı/tarih biçimleri (CurrentCulture) etkilenmesin diye Culture sabit kalır. Tahmin metinleri dilden bağımsızdır: { tr, en } olarak döner.
         */
        // İstek dışındaki işler (ön ısıtma, arka plan servisleri) makinenin diline göre değil, varsayılan dilde (tr) çalışsın.
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("tr");
        services.Configure<RequestLocalizationOptions>(o =>
        {
            string[] languages = ["tr", "en", "de"];
            o.SetDefaultCulture("tr");
            o.AddSupportedUICultures(languages);
            o.FallBackToParentUICultures = true; // "en-US" -> "en"
            o.RequestCultureProviders = [new Microsoft.AspNetCore.Localization.AcceptLanguageHeaderRequestCultureProvider()];
        });

        /*
         * OpenAPI dokümanı ASP.NET Core'un yerleşik üreticisiyle (/openapi/v1.json); arayüz Scalar (/scalar), yalnızca Development.
         * Başlık / açıklama ve Bearer şeması BearerSecurityTransformer'da; korunan uçlarda kilit, anonim uçlarda kilit yok.
         */
        services.AddOpenApi(o =>
        {
            o.AddDocumentTransformer<BearerSecurityTransformer>();
            o.AddOperationTransformer<BearerSecurityTransformer>();
        });

        // Uygulama içi sağlık izleme: veritabanı/Redis/Kafka durumu değişince yöneticiye mail (HealthMonitor bölümü).
        services.Configure<HealthMonitorOptions>(configuration.GetSection(HealthMonitorOptions.Section));
        services.AddHostedService<HealthMonitorService>();

        services.AddCors(o => o.AddDefaultPolicy(p => p
            .WithOrigins(configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [])
            .AllowAnyHeader()
            .AllowAnyMethod()));
    }

    private static void AddForecasting(IServiceCollection services, IConfiguration configuration)
    {
        // Örnekler arası kilit: Redis, Redis'e ulaşılamazsa veritabanı (distributed_locks). İşler ve maç üretim kilidi kullanır.
        services.AddSingleton<DistributedLock>();

        // Tahmin seçimi ayarları; bant ters girilirse (Min > Max) hiçbir seçenek banda girmez, bu yüzden startup'ta doğrulanır.
        services.AddOptions<ForecastOptions>()
            .Bind(configuration.GetSection(ForecastOptions.Section))
            .Validate(o => o.PredictionCount >= 1, "Forecast:PredictionCount en az 1 olmalı.")
            .Validate(o => o.MinPickProbability is >= 0 and <= 100 && o.MaxPickProbability is >= 0 and <= 100
                           && o.MinPickProbability <= o.MaxPickProbability,
                "Forecast:MinPickProbability/MaxPickProbability 0-100 arasında olmalı ve Min <= Max olmalı.")
            .Validate(o => o.MinShownProbability is >= 0 and <= 100, "Forecast:MinShownProbability 0-100 arasında olmalı.")
            .Validate(o => o.DixonColesRho is >= -0.2 and <= 0, "Forecast:DixonColesRho -0,2 ile 0 arasında olmalı.")
            .Validate(o => o.CornersDispersion >= 0 && o.YellowCardsDispersion >= 0, "Forecast:CornersDispersion ve YellowCardsDispersion negatif olamaz.")
            .Validate(o => o.DailyMatchLimit >= 0, "Forecast:DailyMatchLimit negatif olamaz (0 = sınır yok).")
            .Validate(o => o.MarketWeight is >= 0 and <= 1, "Forecast:MarketWeight 0 ile 1 arasında olmalı.")
            .Validate(o => new[] { o.ResultMarketWeight, o.GoalBaselineXgWeight, o.GoalBaselineEloWeight, o.GoalBaselineCupMaxDeviation, o.StatsMaxDeviation, o.AbsenceWeight,
                    o.KeeperAbsenceWeight, o.DefenceAbsenceWeight, o.LineupWeight, o.HeadToHeadWeight, o.DerbyCardFactor, o.SecondLegWeight }
                    .All(v => v is >= 0 and <= 1),
                "Forecast:ResultMarketWeight, GoalBaselineXgWeight, GoalBaselineEloWeight, GoalBaselineCupMaxDeviation, StatsMaxDeviation, AbsenceWeight, KeeperAbsenceWeight, DefenceAbsenceWeight, LineupWeight, HeadToHeadWeight, DerbyCardFactor ve SecondLegWeight 0 ile 1 arasında olmalı.")
            .Validate(o => o.GoalBaselineHalfLifeDays > 0 && o.StatsShrinkMatches >= 0,
                "Forecast:GoalBaselineHalfLifeDays 0'dan büyük, StatsShrinkMatches 0 ya da büyük olmalı.")
            .ValidateOnStart();

        /*
         * Tahminlerin kalıcı kaydı. Kafka kapalıyken (varsayılan) ForecastService doğrudan ForecastStore'a yazar.
         * Kafka açıkken IForecastStore = KafkaForecastPublisher: tahmin "forecast.generated" topic'ine gider, DB'ye ForecastPersistenceConsumer yazar. Kafka'ya ulaşılamazsa publisher yine ForecastStore'a düşer (fallback).
         */
        services.AddScoped<ForecastStore>();
        // Kafka yayıncısının fallback'i (Kafka'ya ulaşılamazsa doğrudan veritabanı); yayıncı Infrastructure'da, ForecastStore'u tanımaz.
        services.AddKeyedScoped<IForecastStore>(KafkaForecastPublisher.DatabaseStoreKey, (sp, _) => sp.GetRequiredService<ForecastStore>());

        /*
         * Mesaj kuyruğu: Kafka ya da RabbitMQ (ikisi aynı anda açık olamaz; açılışta doğrulanır). İkisi de kapalıyken tahmin doğrudan veritabanına yazılır.
         * DLQ yönetimi (panel) her zaman kayıtlı: açık kuyruğun DLQ'sunu gösterir; ikisi de kapalıysa rapor Enabled=false döner.
         */
        var rabbitEnabled = configuration.GetValue<bool>($"{RabbitMqOptions.Section}:{nameof(RabbitMqOptions.Enabled)}");
        services.AddSingleton<KafkaDlqService>();
        if (rabbitEnabled)
        {
            services.AddSingleton<RabbitMqDlqService>();
            services.AddSingleton<IDlqService>(sp => sp.GetRequiredService<RabbitMqDlqService>());
        }
        else
        {
            services.AddSingleton<IDlqService>(sp => sp.GetRequiredService<KafkaDlqService>());
        }

        if (rabbitEnabled)
        {
            // RabbitMQ bağlantısı ve ayar doğrulaması AddInfrastructure'da; yayıncı, tüketici ve sağlık kontrolü burada.
            services.AddScoped<IForecastStore, RabbitMqForecastPublisher>();
            services.AddHostedService<RabbitMqPersistenceConsumer>();
            services.AddHealthChecks()
                .AddCheck<RabbitMqHealthCheck>("rabbitmq", tags: ["ready"], timeout: TimeSpan.FromSeconds(3));
        }
        else if (configuration.GetValue<bool>($"{KafkaOptions.Section}:{nameof(KafkaOptions.Enabled)}"))
        {
            // Kafka üreticisi ve ayar doğrulaması AddInfrastructure'da; yayıncı, okuyucu ve sağlık kontrolü burada.
            services.AddScoped<IForecastStore, KafkaForecastPublisher>();
            services.AddHostedService<ForecastPersistenceConsumer>();
            services.AddHealthChecks()
                .AddCheck<KafkaHealthCheck>("kafka", tags: ["ready"], timeout: TimeSpan.FromSeconds(3));
        }
        else
        {
            services.AddScoped<IForecastStore>(sp => sp.GetRequiredService<ForecastStore>());
        }

        services.AddScoped<IAiUsageStore, AiUsageStore>();

        // Yapay zeka sohbeti: kayıtlı analizlerden cevap (yeni tahmin üretmez).
        services.AddOptions<AskOptions>()
            .Bind(configuration.GetSection(AskOptions.Section))
            .Validate(o => o.DailyCallLimit >= 0, "Ask:DailyCallLimit negatif olamaz (0 = sınır yok).")
            .Validate(o => o.CacheMinutes >= 1, "Ask:CacheMinutes en az 1 olmalı.")
            .ValidateOnStart();
        services.AddScoped<AskService>();

        // Eksik oyuncu araştırması her zaman Gemini (Google araması) ile yapılır; tahmin sağlayıcısı başka olsa da Ai:Gemini anahtarı kullanılır.
        // Retry yok (AI istemcileriyle aynı gerekçe: hata maille bildirilir, tekrar maliyet doğurur).
        services.Configure<AbsencesOptions>(configuration.GetSection(AbsencesOptions.Section));
        services.AddHttpClient<IAbsenceResearcher, GeminiAbsenceResearcher>((sp, c) =>
            {
                var g = sp.GetRequiredService<IOptions<AiOptions>>().Value.Gemini;
                c.BaseAddress = new Uri(string.IsNullOrWhiteSpace(g.BaseUrl) ? "https://generativelanguage.googleapis.com/v1beta/" : g.BaseUrl);
                c.Timeout = TimeSpan.FromSeconds(90);
                if (!string.IsNullOrWhiteSpace(g.ApiKey))
                    c.DefaultRequestHeaders.Add("x-goog-api-key", g.ApiKey);
            });

        // Modelin yazdığı kaynak adreslerini denetler. Gemini anahtarı taşımayan ayrı istemci; yerel/özel IP'lere bağlanmaz, yönlendirme izlemez, proxy kullanmaz (SSRF koruması: SourceLinkChecker).
        // Dayanıklılık hattı eklenmez: ulaşılamayan adres zaten "geçersiz kaynak" sayılır, tekrar yalnızca yanıtı geciktirir.
        services.AddHttpClient<ISourceLinkChecker, SourceLinkChecker>(c =>
            {
                c.Timeout = TimeSpan.FromSeconds(5);
                c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; MatchForecastLinkCheck/1.0; +https://matchforecast.online)");
            })
            .ConfigurePrimaryHttpMessageHandler(PublicOnlyHandler);
        // Haberlerdeki yapay zeka skorlarını sayfasında doğrular; adresler modelden geldiği için aynı korumayla.
        services.AddHttpClient<IPublishedScoreChecker, PublishedScoreChecker>(c =>
            {
                c.Timeout = TimeSpan.FromSeconds(6);
                c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; MatchForecast/1.0; +https://matchforecast.online)");
            })
            .ConfigurePrimaryHttpMessageHandler(PublicOnlyHandler);
        // Haber sitelerinin listelerinden yapay zeka skorları; sayfaları aynı korumalı istemci açar.
        services.AddScoped<ScoreNews>();
        // Aynı listelerden maç önü haberlerindeki eksik oyuncular.
        services.AddScoped<AbsenceNews>();
        static SocketsHttpHandler PublicOnlyHandler() => new()
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            UseProxy = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            ConnectCallback = SourceLinkChecker.ConnectPublicOnlyAsync
        };
        // Elle girilen maç bilgisi düzeltmeleri (Maç bilgileri sekmesi); tamamı tek önbellek kaydında.
        services.AddSingleton<MatchOverrideStore>();
        // Türkiye Kupası ve beIN SPORTS liglerinin kanalları yayıncıların kendi sayfalarından; ana sayfa görüntülenirken okunabildiği için bekleme kısa.
        services.AddHttpClient(nameof(BroadcastPages), c =>
        {
            c.Timeout = TimeSpan.FromSeconds(5);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MatchForecast/1.0 (https://matchforecast.online)");
        });
        services.AddSingleton<BroadcastPages>();
        // Türkiye liglerinin teknik direktörleri (Transfermarkt lig sayfaları); maç açılırken okunabildiği için bekleme kısa.
        services.AddHttpClient(nameof(CoachPages), c =>
        {
            c.Timeout = TimeSpan.FromSeconds(5);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MatchForecast/1.0 (https://matchforecast.online)");
        });
        services.AddSingleton<CoachPages>();
        // Türkiye lig ve kupa maçlarının hakem atamaları (TFF); maç açılırken okunabildiği için bekleme kısa.
        services.AddHttpClient(nameof(RefereePages), c =>
        {
            c.Timeout = TimeSpan.FromSeconds(5);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MatchForecast/1.0 (https://matchforecast.online)");
        });
        services.AddSingleton<RefereePages>();
        // Aynı maçların resmi 11'i (API-Football vermediyse TFF'nin maç sayfasından).
        services.AddSingleton<LineupPages>();
        // Süper Lig ve 1. Lig takımlarının gol türleri (kafa, ayak, penaltı).
        services.AddSingleton<GoalTypePages>();
        services.AddScoped<ForecastService>();
        services.AddSingleton<ForecastCalibrationStore>();
        services.AddScoped<JobRunStore>();
        services.AddSingleton<ForecastDailyLimit>();
    }

    /*
     * Zamanlanmış işler (gece analizi, maç öncesi yenileme, elle başlatılan işler) Hangfire ile çalışır.
     * - Depolama PostgreSQL'dir (Supabase, ayrı "hangfire" şeması; tablolar açılışta Hangfire.PostgreSql tarafından oluşturulur, EF migration'ı yoktur). API birden fazla örnekle çalışsa da her planlı çalışma tek bir örnekte, bir kez yapılır; deploy / yeniden başlatmada iş geçmişi ve kuyruk kaybolmaz, kaçan planlı çalışmayı Hangfire açılışta bir kez tetikler. Bedeli: kuyruk HangfireQueuePollInterval aralıkla sorgulanır.
     * - Connection string yoksa (testler) ya da ortam "Testing" ise bellek içi depolama kullanılır; o durumda kaçan gece analizini DailyForecastCatchUpService telafi eder.
     * Hangfire dashboard açılmaz; durum admin panelindeki sekmeden (GET /api/admin/jobs/daily-forecasts) ve loglardan izlenir.
     * İşlerin planlanması (RecurringJob) uygulama kurulduktan sonra Program.cs'te yapılır.
     */
    private static void AddJobs(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var hangfireConnection = environment.IsEnvironment("Testing") ? null : configuration.GetConnectionString("Supabase");
        var hangfireInMemory = string.IsNullOrWhiteSpace(hangfireConnection);
        services.Configure<DailyForecastOptions>(configuration.GetSection(DailyForecastOptions.Section));
        var dailyForecast = configuration.GetSection(DailyForecastOptions.Section).Get<DailyForecastOptions>() ?? new DailyForecastOptions();
        if (!dailyForecast.Enabled)
            return;

        services.AddHangfire(c =>
        {
            c.SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
                .UseSimpleAssemblyNameTypeSerializer()
                .UseRecommendedSerializerSettings()
                // Her iş ayrı bir iz ve mf.job.duration metriği (OpenTelemetry kapalıyken etkisiz).
                .UseFilter(new TelemetryJobFilter());
            if (hangfireInMemory)
                c.UseInMemoryStorage();
            else
                c.UsePostgreSqlStorage(o => o.UseNpgsqlConnection(hangfireConnection!), new PostgreSqlStorageOptions
                {
                    SchemaName = "hangfire",
                    PrepareSchemaIfNecessary = true,
                    // Varsayılan 15 sn; işler dakikalık planlı olduğundan sık sorgu gerekmez (Supabase yükü).
                    QueuePollInterval = TimeSpan.FromSeconds(15)
                });
        });
        // İki worker: gece analizi (uzun sürebilir) maç öncesi yenilemeyi bekletmesin. Her iş kendi içinde sınırlı: gece analizi maçları sırayla, maç öncesi yenileme Forecast:PreMatchParallelism kadar paralel işler.
        services.AddHangfireServer(o => o.WorkerCount = 2);
        services.AddScoped<DailyForecastJob>();
        services.AddScoped<PreMatchRefreshJob>();
        services.AddScoped<HalfTimeAnalysisJob>();
        // Bellek içi depolamada API planlı saatte kapalıysa kaçan gece analizini açılışta bir kez telafi eder.
        // PostgreSQL depolamada bunu Hangfire kendisi yapar (kaçan planlı çalışma açılışta bir kez tetiklenir).
        if (hangfireInMemory)
            services.AddHostedService<DailyForecastCatchUpService>();
    }

    // Fikstür dosyası ve güncelleyicisi; --update-fixtures komutu da bunu kullanır.
    public static IServiceCollection AddFixtureCalendar(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<FixtureCalendarOptions>()
            .Bind(configuration.GetSection(FixtureCalendarOptions.Section))
            .Validate(o => !string.IsNullOrWhiteSpace(o.Path), "FixtureCalendar:Path boş olamaz.")
            .Validate(o => o.DaysAhead is >= 2 and <= 120, "FixtureCalendar:DaysAhead 2-120 arasında olmalı.")
            .Validate(o => o.DelayMs >= 0, "FixtureCalendar:DelayMs negatif olamaz.");
        services.AddSingleton<FixtureCalendarStore>();
        services.AddScoped<FixtureCalendarUpdater>();

        return services;
    }

    /*
     * İşi v1'de açan / kapatan anahtarlar (JobsV1:*; varsayılan açık). Bütün işleri v1 yapar; v2 (Java) bir işi devralırsa v1'deki buradan kapatılır. Gece analizi ve sağlık izleme: DatabaseSettings.ApplyJobSwitches. Yalnızca ortamdan okunur (.env: JobsV1__ResultSettlement=false); app_settings'e eklenmez, iki sürüm o tabloyu ortak kullanır.
     */
    private static void AddBackgroundWorkers(IServiceCollection services, IConfiguration configuration)
    {
        var jobs = configuration.GetSection("JobsV1");

        // İsabet takibi: biten maçların sonucu API-Football'dan toplanır (Accuracy:*). Fikstür sağlayıcısından ayrı istemci.
        services.Configure<AccuracyOptions>(configuration.GetSection(AccuracyOptions.Section));
        services.AddHttpClient<IMatchResultProvider, ApiFootballResultProvider>((sp, c) =>
            {
                var o = sp.GetRequiredService<IOptions<OddsProviderOptions>>().Value;
                c.BaseAddress = new Uri(o.BaseUrl);
                c.DefaultRequestHeaders.Add("x-apisports-key", o.ApiKey);
            })
            // Fikstür istemcisiyle aynı kural: tekrar günlük kotadan yer, kota handler'ı içte kalır (her deneme kayda girer).
            .AddExternalApiResilience(TimeSpan.FromSeconds(30), maxRetries: 1)
            .AddHttpMessageHandler<ApiFootballQuotaHandler>();
        if (jobs.GetValue("ResultSettlement", true))
            services.AddHostedService<ResultSettlementWorker>();

        // Popüler liglerin önümüzdeki fikstürü: haftada bir dosyaya yazılır (FixtureCalendar:*), "Bana Sor" buradan okur.
        services.AddFixtureCalendar(configuration);
        if (jobs.GetValue("FixtureCalendar", true))
            services.AddHostedService<FixtureCalendarWorker>();

        // Favori maç push bildirimleri (Push:*). VAPID anahtarı yoksa kapalıdır: abonelik ucu 204 döner, tarama başlamaz.
        // Dayanıklılık hattı eklenmez: bildirim POST'tur, tekrar aynı bildirimi iki kez gösterebilir.
        services.Configure<PushOptions>(configuration.GetSection(PushOptions.Section));
        services.AddHttpClient<IPushSender, WebPushSender>(c => c.Timeout = TimeSpan.FromSeconds(10));
        services.AddScoped<PushNotifier>();
        if (jobs.GetValue("FavoriteNotifications", true))
            services.AddHostedService<FavoriteNotificationWorker>();

        if (!jobs.GetValue("Cleanup", true))
            return;

        // Süresi dolmuş refresh token'ları ve kullanılmış/süresi dolmuş şifre sıfırlama kayıtlarını günde bir siler.
        services.AddHostedService<TokenCleanUpWorker>();
        // Tahmin işlem kaydı (forecast_requests) ForecastRequests:RetentionDays gün (varsayılan 30) tutulur; günde bir temizlenir.
        services.AddHostedService<ForecastRequestRetentionWorker>();
    }
}
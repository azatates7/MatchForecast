using MatchForecast.Api.Services.Push;
using MatchForecast.Infrastructure.Weather;
using MatchForecast.Infrastructure.Links;
using Hangfire;
using Hangfire.PostgreSql;
using MatchForecast.Models.Common;
using System.Globalization;
using System.Text;
using System.Threading.RateLimiting;
using NLog;
using NLog.Web;
using MatchForecast.Api.Options;
using MatchForecast.Api.Filter;
using MatchForecast.Logger.Extensions;
using MatchForecast.Logger.Notifications;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using StackExchange.Redis;
using MatchForecast.Api.Services.Security;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Api.Services.Accuracy;
using MatchForecast.Infrastructure.AI.Gemini;
using MatchForecast.Infrastructure.AI.Claude;
using MatchForecast.Infrastructure.AI.Groq;
using MatchForecast.Infrastructure.AI.Ollama;
using MatchForecast.Infrastructure.Email;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Data.Configuration;
using MatchForecast.Api.Services.Health;
using MatchForecast.Api.Services.Settings;
using MatchForecast.Data.Security;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using MatchForecast.Data.Entity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Api.Services.Kafka;
using MatchForecast.Api.Services.Locks;
using MatchForecast.Api.Services.RateLimiting;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.AI;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Kafka;
using MatchForecast.Infrastructure.Persistence;
using MatchForecast.Infrastructure.Referees;
using MatchForecast.Api.Observability;

var logger = LogManager.Setup().LoadConfigurationFromAppSettings().GetCurrentClassLogger();
logger.Debug("Initializing MatchForecast API host...");

try
{
    var builder = WebApplication.CreateBuilder(args);

    // Setup NLog as logging provider
    builder.Logging.ClearProviders();
    builder.Host.UseNLog();

    // OpenTelemetry (izler, metrikler, uyarı / hata logları → Grafana Cloud). OTEL_EXPORTER_OTLP_ENDPOINT yoksa hiçbir şey eklenmez.
    builder.AddTelemetry();

    /*
     * Ayarlar veritabanından (app_settings) yüklenir; servis kayıtlarından ÖNCE olmalı ki aşağıdaki bütün
     * builder.Configuration okumaları ve IOptions bağlamaları DB değerlerini görsün. Migration da burada uygulanır.
     * Ortamdan yalnızca ConnectionStrings:Supabase ve AppSettings:EncryptionKey okunur (bkz. DatabaseSettings).
     */
    var settingsCrypto = await DatabaseSettings.LoadAsync(builder, logger);

    // AppSettingsController'daki güncelleme için. Factory: ayarlar DB'den yüklenmediyse yalnızca kullanıldığında hata verir.
    builder.Services.AddSingleton<IAppSettingsCrypto>(_ => settingsCrypto
        ?? throw new InvalidOperationException("Ayarlar veritabanından yüklenmedi (bağlantı veya AppSettings:EncryptionKey eksik)."));

    // Supabase (PostgreSQL). Connection string repoda değil, user-secrets / env'de: ConnectionStrings:Supabase
    builder.Services.AddDbContext<AppDbContext>(o =>
        AppDbContext.UseDatabase(o, builder.Configuration.GetConnectionString("Supabase")));

    builder.Services.AddOptions<AuthOptions>()
        .Bind(builder.Configuration.GetSection(AuthOptions.Section))
        .Validate(o => Uri.TryCreate(o.PasswordResetUrl, UriKind.Absolute, out _), "Auth:PasswordResetUrl mutlak bir adres olmalı.")
        .Validate(o => o.PasswordResetTokenMinutes > 0, "Auth:PasswordResetTokenMinutes 0'dan büyük olmalı.")
        .ValidateOnStart();
    builder.Services.AddSingleton<GoogleIdTokenValidator>();

    builder.Services.Configure<OddsProviderOptions>(builder.Configuration.GetSection(OddsProviderOptions.Section));
    // API-Football günlük kota takibi: iki API-Football HttpClient'ına handler olarak eklenir (aşağıda).
    builder.Services.AddSingleton<ApiFootballQuotaTracker>();
    // API-Football istek kaydı: handler kuyruğa atar, writer toplu yazar (yönetim paneli → AI kullanımı).
    builder.Services.AddSingleton<ApiFootballRequestLog>();
    builder.Services.AddHostedService<ApiFootballRequestLogWriter>();
    builder.Services.AddTransient<ApiFootballQuotaHandler>();
    builder.Services.Configure<AiOptions>(builder.Configuration.GetSection(AiOptions.Section));
    builder.Services.Configure<AbsencesOptions>(builder.Configuration.GetSection(AbsencesOptions.Section));
    builder.Services.Configure<AccuracyOptions>(builder.Configuration.GetSection(AccuracyOptions.Section));

    // JWT ayarları: eksik/kısa SecretKey ile uygulama hiç ayağa kalkmasın (ilk istekte değil, startup'ta hata).
    builder.Services.AddOptions<JwtOptions>()
        .Bind(builder.Configuration.GetSection(JwtOptions.Section))
        .Validate(o => Encoding.UTF8.GetByteCount(o.SecretKey) >= 32, "Jwt:SecretKey en az 32 byte olmalı (HS256).")
        .Validate(o => !JwtOptions.IsLeakedKey(o.SecretKey),
            "Jwt:SecretKey git geçmişinde açık metin olarak duran eski bir anahtar; yeni bir anahtar üretip app_settings / user-secrets / .env'de değiştirin.")
        .Validate(o => o.ExpiryMinutes > 0 && o.RefreshTokenExpiryDays > 0, "Jwt:ExpiryMinutes ve Jwt:RefreshTokenExpiryDays 0'dan büyük olmalı.")
        .ValidateOnStart();
    builder.Services.AddSingleton<JwtTokenService>();

    // Şifreler PBKDF2 (HMAC-SHA512, 100.000 iterasyon, tuzlu) ile hash'lenir. ASP.NET Core'un içinde; ek paket gerekmez.
    builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
    builder.Services.AddScoped<AuthService>();
    builder.Services.AddScoped<TwoFactorService>();

    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

    // JwtBearer ayarları IOptions<JwtOptions> üzerinden lazy kurulur (HttpClient kayıtlarındaki gibi); testlerde override edilebilir.
    builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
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
    builder.Services.AddAuthorization(o =>
    {
        o.FallbackPolicy = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .Build();
        o.AddPolicy(GuestAccess.NotGuestPolicy, p => p
            .RequireAuthenticatedUser()
            .RequireAssertion(c => !GuestAccess.IsGuest(c.User)));
    });
    // [RequirePermission(...)] → "perm:{anahtar}" policy'leri çalışma anında üretilir (PermissionAuthorization.cs).
    builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
    builder.Services.AddScoped<PermissionResolver>();
    builder.Services.AddScoped<AdminGuard>();
    builder.Services.AddProblemDetails();

    /*
     * Sağlık kontrolleri (ek paket gerekmez). "ready" etiketliler /healthz/ready'de çalışır. Zaman aşımı kısa tutulur:
     * Supabase duraklatılmışsa bağlantı denemesi uzun sürebilir, sağlık isteği askıda kalmasın.
     */
    builder.Services.AddHealthChecks()
        .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"], timeout: TimeSpan.FromSeconds(5))
        .AddCheck<RedisHealthCheck>("redis", tags: ["ready"], timeout: TimeSpan.FromSeconds(3));

    // Controllers klasöründeki [ApiController] sınıfları otomatik keşfedilir; yeni endpoint için Program.cs'e dokunmaya gerek yok.
    builder.Services.AddControllers();

    /*
     * i18n: Accept-Language başlığına göre CurrentUICulture ayarlanır (tr veya en; desteklenmeyen/eksikse tr).
     * Kullanıcıya dönen mesajlar Lang.T("...", "...") ile seçilir. Yalnızca UI kültürü değişir; sayı/tarih biçimleri
     * (CurrentCulture) etkilenmesin diye Culture sabit kalır. Tahmin metinleri dilden bağımsızdır: { tr, en } olarak döner.
     */
    // İstek dışındaki işler (ön ısıtma, arka plan servisleri) makinenin diline göre değil, varsayılan dilde (tr) çalışsın.
    CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("tr");
    builder.Services.Configure<RequestLocalizationOptions>(o =>
    {
        string[] languages = ["tr", "en"];
        o.SetDefaultCulture("tr");
        o.AddSupportedUICultures(languages);
        o.FallBackToParentUICultures = true; // "en-US" -> "en"
        o.RequestCultureProviders = [new Microsoft.AspNetCore.Localization.AcceptLanguageHeaderRequestCultureProvider()];
    });

    builder.Services.AddOpenApi();
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(c =>
    {
        c.SwaggerDoc("v1", new()
        {
            Title = "MatchForecast API",
            Version = "v1",
            Description = "Futbol maçları ve LLM (Gemini / Claude / Ollama) destekli tahmin analizi API'si. Accept-Language: tr | en"
        });

        // Swagger UI "Authorize" butonu: ApiKey tipi değeri header'a olduğu gibi yazdığından değer "Bearer {token}" formatında girilir.
        c.AddSecurityDefinition(BearerSecurityOperationFilter.SchemeName, new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "Authorization",
            Description = "GET /api/auth/token ile aldığınız token'ı \"Bearer {accessToken}\" formatında girin."
        });
        c.OperationFilter<BearerSecurityOperationFilter>();
    });

    builder.Services.AddHttpClient<IOddsProvider, ApiFootballOddsProvider>((sp, c) =>
    {
        var o = sp.GetRequiredService<IOptions<OddsProviderOptions>>().Value;
        c.BaseAddress = new Uri(o.BaseUrl);
        c.DefaultRequestHeaders.Add("x-apisports-key", o.ApiKey);
    })
    .AddHttpMessageHandler<ApiFootballQuotaHandler>(); // Günlük kota başlıklarını okur (ApiFootballQuotaTracker).

    // AI sağlayıcısı Ai:Provider ile seçilir; iki sağlayıcının anahtarı user-secrets'ta aynı anda durabilir.
    // Boş ya da tanımsızsa Gemini (AiOptions.CurrentModel ile aynı kural). "?? " yetmez: appsettings'te "" olunca boş metin gelir.
    var aiProvider = builder.Configuration[$"{AiOptions.Section}:{nameof(AiOptions.Provider)}"] is { } configured
                     && !string.IsNullOrWhiteSpace(configured) ? configured.Trim() : "Gemini";
    if (aiProvider.Equals("Gemini", StringComparison.OrdinalIgnoreCase))
    {
        builder.Services.AddHttpClient<IForecastAiClient, GeminiForecastClient>((sp, c) =>
        {
            var o = sp.GetRequiredService<IOptions<AiOptions>>().Value.Gemini;
            c.BaseAddress = new Uri(o.BaseUrl);
            c.Timeout = TimeSpan.FromSeconds(90);
            c.DefaultRequestHeaders.Add("x-goog-api-key", o.ApiKey);
        });
    }
    else if (aiProvider.Equals("Claude", StringComparison.OrdinalIgnoreCase))
    {
        builder.Services.AddHttpClient<IForecastAiClient, ClaudeForecastClient>((sp, c) =>
        {
            var o = sp.GetRequiredService<IOptions<AiOptions>>().Value.Claude;
            c.BaseAddress = new Uri(o.BaseUrl);
            c.Timeout = TimeSpan.FromSeconds(90);
            c.DefaultRequestHeaders.Add("x-api-key", o.ApiKey);
            c.DefaultRequestHeaders.Add("anthropic-version", "2023-06-01");
        });
    }
    else if (aiProvider.Equals("Groq", StringComparison.OrdinalIgnoreCase))
    {
        builder.Services.AddHttpClient<IForecastAiClient, GroqForecastClient>((sp, c) =>
        {
            var o = sp.GetRequiredService<IOptions<AiOptions>>().Value.Groq;
            c.BaseAddress = new Uri(o.BaseUrl);
            c.Timeout = TimeSpan.FromSeconds(90);
            c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", o.ApiKey);
        });
    }
    else if (aiProvider.Equals("Ollama", StringComparison.OrdinalIgnoreCase))
    {
        builder.Services.AddHttpClient<IForecastAiClient, OllamaForecastClient>((sp, c) =>
        {
            var o = sp.GetRequiredService<IOptions<AiOptions>>().Value.Ollama;
            c.BaseAddress = new Uri(o.BaseUrl);
            // Yerel model yavaş olabilir (ilk istekte model belleğe de yüklenir); süre ayardan gelir.
            c.Timeout = TimeSpan.FromSeconds(o.TimeoutSeconds);
            if (!string.IsNullOrWhiteSpace(o.ApiKey))
                c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", o.ApiKey);
        });
    }
    else
    {
        throw new InvalidOperationException($"Ai:Provider geçersiz: '{aiProvider}'. 'Gemini', 'Claude', 'Groq' veya 'Ollama' olmalı.");
    }

    /*
     * SMTP ile hata bildirimi. Enabled=false iken notifier yine kayıtlıdır ama Notify hiçbir şey yapmaz; böylece
     * testler ve yerel geliştirme mail ayarı olmadan çalışır. Enabled=true iken eksik ayarla uygulama başlamaz
     * (ilk hatada sessizce mail gitmemesi yerine startup'ta görünür hata).
     */
    builder.Services.AddOptions<SmtpOptions>()
        .Bind(builder.Configuration.GetSection(SmtpOptions.Section))
        .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.Host), "Smtp:Host boş olamaz.")
        .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.Username), "Smtp:Username (Gmail adresi) boş olamaz.")
        .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.Password), "Smtp:Password (Gmail Uygulama Şifresi) boş olamaz.")
        .Validate(o => !o.Enabled || o.AdminEmails.Any(a => !string.IsNullOrWhiteSpace(a)), "Smtp:AdminEmails en az bir adres içermeli.")
        .ValidateOnStart();
    builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
    // Aynı instance hem IErrorNotifier (middleware kuyruğa yazar) hem hosted service (kuyruktan okuyup gönderir) olur.
    builder.Services.AddSingleton<EmailErrorNotifier>();
    builder.Services.AddSingleton<IErrorNotifier>(sp => sp.GetRequiredService<EmailErrorNotifier>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<EmailErrorNotifier>());
    // Uygulama istek kabul etmeye hazır olduğunda bir kez "başlatıldı" maili (Smtp:SendStartupNotification).
    builder.Services.AddHostedService<StartupNotificationService>();

    // Uygulama içi sağlık izleme: veritabanı/Redis/Kafka durumu değişince yöneticiye mail (HealthMonitor bölümü).
    builder.Services.Configure<HealthMonitorOptions>(builder.Configuration.GetSection(HealthMonitorOptions.Section));
    builder.Services.AddHostedService<HealthMonitorService>();

    // InstanceName boş olursa Cache Temizle "*" desenine düşüp Redis'teki her şeyi silerdi; bu yüzden startup'ta doğrulanır.
    builder.Services.AddOptions<RedisOptions>()
        .Bind(builder.Configuration.GetSection(RedisOptions.Section))
        .Validate(o => !string.IsNullOrWhiteSpace(o.ConnectionString), "Redis:ConnectionString boş olamaz.")
        .Validate(o => !string.IsNullOrWhiteSpace(o.InstanceName), "Redis:InstanceName boş olamaz.")
        .ValidateOnStart();

    builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
    {
        var o = sp.GetRequiredService<IOptions<RedisOptions>>().Value;
        var config = ConfigurationOptions.Parse(o.ConnectionString);
        // Redis kapalıyken uygulama çökmesin, arka planda yeniden bağlansın.
        config.AbortOnConnectFail = false;
        // Bağlantı yokken komutlar kuyrukta beklemesin, hemen hata versin (servis bunu cache miss sayar).
        config.BacklogPolicy = BacklogPolicy.FailFast;
        return ConnectionMultiplexer.Connect(config);
    });
    builder.Services.AddSingleton<IRedisCacheService, RedisCacheService>();
    // Örnekler arası kilit: Redis, Redis'e ulaşılamazsa veritabanı (distributed_locks). İşler ve maç üretim kilidi kullanır.
    builder.Services.AddSingleton<DistributedLock>();

    // Tahmin seçimi ayarları; bant ters girilirse (Min > Max) hiçbir seçenek banda girmez, bu yüzden startup'ta doğrulanır.
    builder.Services.AddOptions<ForecastOptions>()
        .Bind(builder.Configuration.GetSection(ForecastOptions.Section))
        .Validate(o => o.PredictionCount >= 1, "Forecast:PredictionCount en az 1 olmalı.")
        .Validate(o => o.MinPickProbability is >= 0 and <= 100 && o.MaxPickProbability is >= 0 and <= 100
                       && o.MinPickProbability <= o.MaxPickProbability,
            "Forecast:MinPickProbability/MaxPickProbability 0-100 arasında olmalı ve Min <= Max olmalı.")
        .Validate(o => o.MinShownProbability is >= 0 and <= 100, "Forecast:MinShownProbability 0-100 arasında olmalı.")
        .Validate(o => o.DixonColesRho is >= -0.2 and <= 0, "Forecast:DixonColesRho -0,2 ile 0 arasında olmalı.")
        .Validate(o => o.CornersDispersion >= 0 && o.YellowCardsDispersion >= 0, "Forecast:CornersDispersion ve YellowCardsDispersion negatif olamaz.")
        .Validate(o => o.DailyMatchLimit >= 0, "Forecast:DailyMatchLimit negatif olamaz (0 = sınır yok).")
        .Validate(o => o.MarketWeight is >= 0 and <= 1, "Forecast:MarketWeight 0 ile 1 arasında olmalı.")
        .ValidateOnStart();
    /*
     * Tahminlerin kalıcı kaydı. Kafka kapalıyken (varsayılan) ForecastService doğrudan ForecastStore'a yazar.
     * Kafka açıkken IForecastStore = KafkaForecastPublisher: tahmin "forecast.generated" topic'ine gider, DB'ye
     * ForecastPersistenceConsumer yazar. Kafka'ya ulaşılamazsa publisher yine ForecastStore'a düşer (fallback).
     */
    builder.Services.AddOptions<KafkaOptions>()
        .Bind(builder.Configuration.GetSection(KafkaOptions.Section))
        .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.BootstrapServers), "Kafka:BootstrapServers boş olamaz.")
        .Validate(o => !o.Enabled || (!string.IsNullOrWhiteSpace(o.ForecastGeneratedTopic) && !string.IsNullOrWhiteSpace(o.ForecastGeneratedDlqTopic)
                                      && o.ForecastGeneratedTopic != o.ForecastGeneratedDlqTopic),
            "Kafka:ForecastGeneratedTopic ve Kafka:ForecastGeneratedDlqTopic dolu ve birbirinden farklı olmalı.")
        .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.PersistenceGroupId), "Kafka:PersistenceGroupId boş olamaz.")
        .Validate(o => !o.Enabled || (o.TopicPartitions >= 1 && o.TopicReplicationFactor >= 1 && o.MessageTimeoutMs > 0 && o.MaxPersistAttempts >= 1),
            "Kafka:TopicPartitions, TopicReplicationFactor, MessageTimeoutMs ve MaxPersistAttempts pozitif olmalı.")
        .ValidateOnStart();
    builder.Services.AddScoped<ForecastStore>();
    // Kafka yayıncısının fallback'i (Kafka'ya ulaşılamazsa doğrudan veritabanı); yayıncı Infrastructure'da, ForecastStore'u tanımaz.
    builder.Services.AddKeyedScoped<IForecastStore>(KafkaForecastPublisher.DatabaseStoreKey, (sp, _) => sp.GetRequiredService<ForecastStore>());

    // DLQ yönetimi (panel): Kafka kapalıyken de kayıtlı; rapor Enabled=false döner.
    builder.Services.AddSingleton<KafkaDlqService>();
    var kafkaEnabled = builder.Configuration.GetValue<bool>($"{KafkaOptions.Section}:{nameof(KafkaOptions.Enabled)}");
    if (kafkaEnabled)
    {
        // Producer thread-safe ve pahalı; uygulama boyunca tek instance. Container kapanırken dispose edilir.
        builder.Services.AddSingleton<Confluent.Kafka.IProducer<int, string>>(sp => KafkaClientFactory.CreateProducer(
            sp.GetRequiredService<IOptions<KafkaOptions>>().Value,
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("Kafka")));
        builder.Services.AddScoped<IForecastStore, KafkaForecastPublisher>();
        builder.Services.AddHostedService<ForecastPersistenceConsumer>();
        builder.Services.AddHealthChecks()
            .AddCheck<KafkaHealthCheck>("kafka", tags: ["ready"], timeout: TimeSpan.FromSeconds(3));
    }
    else
    {
        builder.Services.AddScoped<IForecastStore>(sp => sp.GetRequiredService<ForecastStore>());
    }

    builder.Services.AddScoped<IAiUsageStore, AiUsageStore>();

    // Eksik oyuncu araştırması her zaman Gemini (Google araması) ile yapılır; tahmin sağlayıcısı başka olsa da Ai:Gemini anahtarı kullanılır.
    builder.Services.AddHttpClient<IAbsenceResearcher, GeminiAbsenceResearcher>((sp, c) =>
    {
        var g = sp.GetRequiredService<IOptions<AiOptions>>().Value.Gemini;
        c.BaseAddress = new Uri(string.IsNullOrWhiteSpace(g.BaseUrl) ? "https://generativelanguage.googleapis.com/v1beta/" : g.BaseUrl);
        c.Timeout = TimeSpan.FromSeconds(90);
        if (!string.IsNullOrWhiteSpace(g.ApiKey))
            c.DefaultRequestHeaders.Add("x-goog-api-key", g.ApiKey);
    });

    // Modelin yazdığı kaynak adreslerini denetler. Gemini anahtarı taşımayan ayrı istemci; yerel/özel IP'lere bağlanmaz,
    // yönlendirme izlemez, proxy kullanmaz (SSRF koruması: SourceLinkChecker).
    builder.Services.AddHttpClient<ISourceLinkChecker, SourceLinkChecker>(c =>
        {
            c.Timeout = TimeSpan.FromSeconds(5);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; MatchForecastLinkCheck/1.0; +https://matchforecast.online)");
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            ConnectCallback = SourceLinkChecker.ConnectPublicOnlyAsync
        });
    builder.Services.AddScoped<ForecastService>();
    builder.Services.AddScoped<JobRunStore>();
    builder.Services.AddSingleton<ForecastDailyLimit>();

    /*
     * Zamanlanmış işler (gece analizi, maç öncesi yenileme, elle başlatılan işler) Hangfire ile çalışır.
     * - Depolama PostgreSQL'dir (Supabase, ayrı "hangfire" şeması; tablolar açılışta Hangfire.PostgreSql tarafından
     *   oluşturulur, EF migration'ı yoktur). API birden fazla örnekle çalışsa da her planlı çalışma tek bir örnekte, bir kez
     *   yapılır; deploy / yeniden başlatmada iş geçmişi ve kuyruk kaybolmaz, kaçan planlı çalışmayı Hangfire açılışta bir
     *   kez tetikler. Bedeli: kuyruk HangfireQueuePollInterval aralıkla sorgulanır.
     * - Connection string yoksa (testler) ya da ortam "Testing" ise bellek içi depolama kullanılır; o durumda kaçan gece
     *   analizini DailyForecastCatchUpService telafi eder.
     * Hangfire dashboard açılmaz; durum admin panelindeki sekmeden (GET /api/admin/jobs/daily-forecasts) ve loglardan izlenir.
     */
    var hangfireConnection = builder.Environment.IsEnvironment("Testing") ? null : builder.Configuration.GetConnectionString("Supabase");
    var hangfireInMemory = string.IsNullOrWhiteSpace(hangfireConnection);
    builder.Services.Configure<DailyForecastOptions>(builder.Configuration.GetSection(DailyForecastOptions.Section));
    // Transfermarkt bağlantıları: API-Football → Transfermarkt eşleştirmesini reep CSV'lerinden içe aktaran iş.
    // people.csv büyük olduğu için uzun zaman aşımı; GitHub kimliksiz isteklerde User-Agent ister.
    builder.Services.Configure<TransfermarktOptions>(builder.Configuration.GetSection(TransfermarktOptions.Section));
    builder.Services.AddHttpClient<TransfermarktImportJob>(c =>
    {
        c.Timeout = TimeSpan.FromMinutes(15);
        c.DefaultRequestHeaders.UserAgent.ParseAdd("MatchForecast/1.0");
    });
    var dailyForecast = builder.Configuration.GetSection(DailyForecastOptions.Section).Get<DailyForecastOptions>() ?? new DailyForecastOptions();
    if (dailyForecast.Enabled)
    {
        builder.Services.AddHangfire(c =>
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
        // İki worker: gece analizi (uzun sürebilir) maç öncesi yenilemeyi bekletmesin. Her iş kendi içinde sınırlı:
        // gece analizi maçları sırayla, maç öncesi yenileme Forecast:PreMatchParallelism kadar paralel işler.
        builder.Services.AddHangfireServer(o => o.WorkerCount = 2);
        builder.Services.AddScoped<DailyForecastJob>();
        builder.Services.AddScoped<PreMatchRefreshJob>();
        builder.Services.AddScoped<HalfTimeAnalysisJob>();
        // Bellek içi depolamada API planlı saatte kapalıysa kaçan gece analizini açılışta bir kez telafi eder.
        // PostgreSQL depolamada bunu Hangfire kendisi yapar (kaçan planlı çalışma açılışta bir kez tetiklenir).
        if (hangfireInMemory)
            builder.Services.AddHostedService<DailyForecastCatchUpService>();
    }

    // Maç saatindeki hava (Open-Meteo, stat şehri): tahmin prompt'una girer; kapalıysa / hata olursa tahmin havasız üretilir.
    builder.Services.Configure<WeatherOptions>(builder.Configuration.GetSection(WeatherOptions.Section));
    builder.Services.AddHttpClient<IWeatherProvider, OpenMeteoWeatherProvider>(c => c.Timeout = TimeSpan.FromSeconds(10));

    // Hakem fotoğrafı (Wikidata / Wikimedia Commons). Wikimedia, istemcinin kendini tanıtan bir User-Agent göndermesini ister.
    builder.Services.AddHttpClient<IRefereePhotoProvider, WikidataRefereePhotoProvider>(c =>
    {
        c.Timeout = TimeSpan.FromSeconds(8);
        c.DefaultRequestHeaders.UserAgent.ParseAdd("MatchForecast/1.0 (https://matchforecast.online)");
    });

    // İsabet takibi: biten maçların sonucu API-Football'dan toplanır (Accuracy:*). Fikstür sağlayıcısından ayrı istemci.
    builder.Services.AddHttpClient<IMatchResultProvider, ApiFootballResultProvider>((sp, c) =>
    {
        var o = sp.GetRequiredService<IOptions<OddsProviderOptions>>().Value;
        c.BaseAddress = new Uri(o.BaseUrl);
        c.Timeout = TimeSpan.FromSeconds(30);
        c.DefaultRequestHeaders.Add("x-apisports-key", o.ApiKey);
    })
    .AddHttpMessageHandler<ApiFootballQuotaHandler>();
    builder.Services.AddHostedService<ResultSettlementWorker>();

    // Favori maç push bildirimleri (Push:*). VAPID anahtarı yoksa kapalıdır: abonelik ucu 204 döner, tarama başlamaz.
    builder.Services.Configure<PushOptions>(builder.Configuration.GetSection(PushOptions.Section));
    builder.Services.AddHttpClient<IPushSender, WebPushSender>(c => c.Timeout = TimeSpan.FromSeconds(10));
    builder.Services.AddScoped<PushNotifier>();
    builder.Services.AddHostedService<FavoriteNotificationWorker>();

    // Süresi dolmuş refresh token'ları ve kullanılmış/süresi dolmuş şifre sıfırlama kayıtlarını günde bir siler.
    builder.Services.AddHostedService<TokenCleanUpWorker>();
    // Tahmin işlem kaydı (forecast_requests) ForecastRequests:RetentionDays gün (varsayılan 30) tutulur; günde bir temizlenir.
    builder.Services.AddHostedService<ForecastRequestRetentionWorker>();

    /*
     * Rate limiting (ASP.NET Core'un yerleşik middleware'i, ek paket gerekmez). Policy'ler endpoint'lere
     * [EnableRateLimiting] ile bağlanır; attribute'u olmayan endpoint'ler etkilenmez. Ayrıntılar RateLimitOptions'ta.
     */
    var rateLimit = builder.Configuration.GetSection(RateLimitOptions.Section).Get<RateLimitOptions>() ?? new RateLimitOptions();

    /*
     * İstemci IP'si. Cloudflare -> cloudflared -> nginx -> API zincirinde bağlantı adresi (ve X-Forwarded-For'un son değeri)
     * cloudflared container'ıdır; herkes aynı IP'yi paylaşır ve limit tüm site için ortak olurdu. Cloudflare gerçek IP'yi
     * CF-Connecting-IP ile gönderir; nginx bu header'ı olduğu gibi iletir.
     */
    string ClientIp(HttpContext http) =>
        rateLimit.TrustCloudflareHeader
        && http.Request.Headers.TryGetValue("CF-Connecting-IP", out var cfIp)
        && !string.IsNullOrWhiteSpace(cfIp)
            ? cfIp.ToString()
            : http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    /*
     * Sayaçlar Redis'te (RedisFixedWindowRateLimiter, sabit pencere): API birden fazla örnekle çalışsa da limit ortak
     * sayılır. Redis'e ulaşılamazsa o sırada örnek başına bellek içi sayaca düşülür (istekler engellenmez).
     * Limit aşılınca beklemeden 429 (kuyruk yok).
     */
    static RateLimitPartition<string> RedisWindow(HttpContext http, string policy, string partition, int permitLimit, TimeSpan window) =>
        RateLimitPartition.Get($"{policy}:{partition}", key => new RedisFixedWindowRateLimiter(
            http.RequestServices.GetRequiredService<IRedisCacheService>(), key, permitLimit, window));

    builder.Services.AddRateLimiter(o =>
    {
        o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

        o.AddPolicy(RateLimitOptions.TokenPolicy, http => RedisWindow(http, RateLimitOptions.TokenPolicy,
            ClientIp(http), rateLimit.TokenPermitLimit, TimeSpan.FromSeconds(rateLimit.TokenWindowSeconds)));

        // Giriş yapmış kullanıcı başına; token'sız istek zaten 401 alır (limiter yetkilendirmeden sonra çalışır).
        o.AddPolicy(RateLimitOptions.AiPolicy, http => RedisWindow(http, RateLimitOptions.AiPolicy,
            // Misafirlerin hepsi aynı hesabı (aynı sub) kullanır; tek sayacı paylaşmasınlar diye misafir IP'ye göre sayılır.
            http.User.FindFirst("sub")?.Value is { } userId && !GuestAccess.IsGuest(http.User) ? $"user:{userId}" : $"ip:{ClientIp(http)}",
            rateLimit.AiPermitLimit, TimeSpan.FromMinutes(rateLimit.AiWindowMinutes)));

        // Tek (global) sayaç: pencere (60 dk) ilk temizlemeyle başlar, dolunca hak yenilenir.
        o.AddPolicy(RateLimitOptions.CacheClearPolicy, http => RedisWindow(http, RateLimitOptions.CacheClearPolicy,
            "global", rateLimit.CacheClearPermitLimit, TimeSpan.FromMinutes(rateLimit.CacheClearWindowMinutes)));

        // Frontend (api.ts) hata mesajını ProblemDetails "detail" alanından okuduğu için 429 da aynı formatta döner.
        o.OnRejected = (ctx, ct) =>
        {
            var http = ctx.HttpContext;
            var policy = http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;

            string detail;
            if (policy == RateLimitOptions.CacheClearPolicy)
            {
                // Saat cinsinden bekleme mesajda verilmez; pencere uzun olduğu için genel mesaj gösterilir.
                detail = Lang.T(
                    $"Cache temizleme {rateLimit.CacheClearWindowMinutes} dakika içinde en fazla {rateLimit.CacheClearPermitLimit} kez yapılabilir. Daha sonra tekrar deneyin.",
                    $"The cache can be cleared at most {rateLimit.CacheClearPermitLimit} times in {rateLimit.CacheClearWindowMinutes} minutes. Please try again later.");
            }
            else if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            {
                var seconds = (int)Math.Ceiling(retryAfter.TotalSeconds);
                http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                detail = Lang.T($"Çok fazla istek gönderildi. {seconds} saniye sonra tekrar deneyin.", $"Too many requests. Please try again in {seconds} seconds.");
            }
            else
            {
                detail = Lang.T("Çok fazla istek gönderildi. Biraz sonra tekrar deneyin.", "Too many requests. Please try again a little later.");
            }

            return new ValueTask(Results.Problem(detail: detail, statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(http));
        };
    });

    builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
        .WithOrigins(builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [])
        .AllowAnyHeader()
        .AllowAnyMethod()));

    var app = builder.Build();

    // Bekleyen migration'ları uygular; ardından seed (AppDbContext.OnConfiguring → UseAsyncSeeding) çalışır.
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
    
    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi().AllowAnonymous(); // Endpoint olduğu için fallback policy'ye takılmasın.
        app.UseSwagger();
        app.UseSwaggerUI(c =>
        {
            c.SwaggerEndpoint("/swagger/v1/swagger.json", "MatchForecast API v1");
        });
    }

    // Zamanlama: DailyForecast:Times (panelden yönetilir) veya eski DailyForecast:Cron; ayrıntılar DailyForecastSchedule'da.
    if (dailyForecast.Enabled)
    {
        var recurring = app.Services.GetRequiredService<IRecurringJobManager>();
        DailyForecastSchedule.Register(recurring, dailyForecast);
        // Maç öncesi yenileme (Forecast:PreMatchRefresh); 5 dakikada bir tarar.
        PreMatchRefreshJob.Register(recurring,
            app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<ForecastOptions>>().Value);
        // İkinci yarı analizi zamanlanmaz; admin panelinden elle başlatılır (JobsController). Eski kayıt varsa silinir.
        recurring.RemoveIfExists(HalfTimeAnalysisJob.JobId);

        // Transfermarkt eşleştirmesi hiç içe aktarılmadıysa ya da eski biçimdeyse (kulüp ad anahtarı yok) açılışta kuyruğa
        // alınır; sonrasında elle (POST api/admin/links/transfermarkt/import).
        if (app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<TransfermarktOptions>>().Value.ImportOnStartup)
        {
            try
            {
                using var scope = app.Services.CreateScope();
                if (!await scope.ServiceProvider.GetRequiredService<AppDbContext>().TransfermarktLinks
                        .AnyAsync(x => x.Kind == MatchForecast.Data.Entity.TransfermarktLinkKinds.Team && x.NameKey != ""))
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

    // Liveness: süreç ayakta ve istek alıyor mu? Bağımlılıklara bakmaz (DB düştü diye container yeniden başlatılmasın).
    app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();

    // Readiness: veritabanı ve Redis'e ulaşılıyor mu? DB yoksa 503, Redis yoksa 200 + "Degraded".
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
using MatchForecast.Infrastructure.AI;
using MatchForecast.Infrastructure.AI.Claude;
using MatchForecast.Infrastructure.AI.Gemini;
using MatchForecast.Infrastructure.AI.Groq;
using MatchForecast.Infrastructure.AI.Ollama;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Email;
using MatchForecast.Infrastructure.FootballSource;
using MatchForecast.Infrastructure.Http;
using MatchForecast.Infrastructure.Kafka;
using MatchForecast.Infrastructure.RabbitMq;
using MatchForecast.Infrastructure.Links;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Infrastructure.Referees;
using MatchForecast.Infrastructure.Sms;
using MatchForecast.Infrastructure.Weather;
using MatchForecast.Logger.Notifications;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace MatchForecast.Infrastructure;

/*
 * Infrastructure katmanının servis kayıtları (Program.cs: builder.Services.AddInfrastructure(builder.Configuration)).
 * Dış servis istemcileri ve ayarları: API-Football, AI sağlayıcısı, SMTP, SMS, Redis, Kafka üreticisi, hava durumu, hakem fotoğrafı, Transfermarkt. Ayar doğrulamaları (ValidateOnStart) burada; eksik ayarla uygulama startup'ta durur.
 * Api'de kalanlar: iş mantığı, Kafka okuyucusu / DLQ / tahmin deposu seçimi, sağlık kontrolleri, işler (Hangfire).
 * Bu sınıf yalnızca ayarları okur; DB'den yüklenen ayarlar (DatabaseSettings) bu çağrıdan ÖNCE yüklenmiş olmalı.
 */
public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // Saat tek yerden: servisler DateTime.Now yerine TimeProvider alır (testlerde FakeTimeProvider ile değiştirilebilir).
        services.TryAddSingleton(TimeProvider.System);
        AddApiFootball(services, configuration);
        AddAi(services, configuration);
        AddEmail(services, configuration);
        AddSms(services, configuration);
        AddRedis(services, configuration);
        AddKafka(services, configuration);
        AddRabbitMq(services, configuration);
        AddExternalData(services, configuration);

        return services;
    }

    private static void AddApiFootball(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<OddsProviderOptions>(configuration.GetSection(OddsProviderOptions.Section));
        // Günlük kota takibi: API-Football HttpClient'larına handler olarak eklenir (Api'deki sonuç istemcisi de kullanır).
        services.AddSingleton<ApiFootballQuotaTracker>();
        // İstek kaydı: handler kuyruğa atar, writer toplu yazar (yönetim paneli => AI kullanımı).
        services.AddSingleton<ApiFootballRequestLog>();
        services.AddHostedService<ApiFootballRequestLogWriter>();
        services.AddTransient<ApiFootballQuotaHandler>();

        // Seçilebilir ikinci kaynak: Bzzoiro (OddsProvider:Sources; yönetim paneli => Veri kaynağı).
        services.AddSingleton<FootballSources>();
        services.AddSingleton<FootballLinks>();
        services.AddSingleton<BzzoiroClient>();
        services.AddSingleton<BzzoiroFootball>();
        services.AddTransient<FootballSourceHandler>();
        // Bzzoiro'da olmayan seçili takım maçları (GapMatches): doğrudan API-Football'a gider, kaynak seçiminden geçmez.
        services.AddSingleton<GapMatches>();
        services.AddSingleton<GapMatchUpdater>();
        services.AddHostedService<GapMatchWorker>();
        services.AddHttpClient(GapMatchUpdater.HttpClientName).AddApiFootball().AddHttpMessageHandler<ApiFootballQuotaHandler>();
        services.AddTransient<BzzoiroRequestHandler>();
        // Kayıt en içte: tekrar denemeleri de kotadan yer ve ayrı satır olur.
        services.AddHttpClient(BzzoiroClient.HttpClientName).AddExternalApiResilience(TimeSpan.FromSeconds(10), maxRetries: 1).AddHttpMessageHandler<BzzoiroRequestHandler>();

        services.AddHttpClient<IOddsProvider, ApiFootballOddsProvider>().AddFootballSource();
        // v2 (Java) futbol verisini v1 üzerinden okur (FootballGatewayController): kaynak seçimi iki sitede de aynı olur.
        services.AddHttpClient(GatewayHttpClientName).AddFootballSource();
    }

    public const string GatewayHttpClientName = "football-gateway";

    /// <summary>
    /// API-Football adresini, anahtarını, tekrar kuralını, kaynak seçimini ve kota kaydını istemciye ekler; futbol verisi okuyan bütün istemciler bunu kullanır.
    /// </summary>
    /// <param name="builder">HttpClient kurucusu.</param>
    /// <returns>Aynı kurucu.</returns>
    public static IHttpClientBuilder AddFootballSource(this IHttpClientBuilder builder) => builder.AddApiFootball()
        .AddHttpMessageHandler<FootballSourceHandler>()
        .AddHttpMessageHandler<ApiFootballQuotaHandler>();

    private static IHttpClientBuilder AddApiFootball(this IHttpClientBuilder builder) => builder
        .ConfigureHttpClient((sp, c) =>
        {
            var o = sp.GetRequiredService<IOptions<OddsProviderOptions>>().Value;
            c.BaseAddress = new Uri(o.BaseUrl);
            c.DefaultRequestHeaders.Add("x-apisports-key", o.ApiKey);
        })
        // Tekrar günlük kotadan yer; bu yüzden tek tekrar. Kota handler'ı en içte: yalnızca API-Football'a giden denemeler kayda girer.
        .AddExternalApiResilience(TimeSpan.FromSeconds(30), maxRetries: 1);

    // AI istemcilerine bilerek dayanıklılık hattı (retry) eklenmez: hata zaten mail ile bildirilir, genel bir kesintide tekrar denemeler yalnızca maliyeti ve kota kullanımını artırır. Tek deneme, 90 sn zaman aşımı.
    // AI sağlayıcısı Ai:Provider ile seçilir; iki sağlayıcının anahtarı user-secrets'ta aynı anda durabilir.
    // Boş ya da tanımsızsa Gemini (AiOptions.CurrentModel ile aynı kural). "?? " yetmez: appsettings'te "" olunca boş metin gelir.
    private static void AddAi(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AiOptions>(configuration.GetSection(AiOptions.Section));

        var aiProvider = configuration[$"{AiOptions.Section}:{nameof(AiOptions.Provider)}"] is { } configured
                         && !string.IsNullOrWhiteSpace(configured) ? configured.Trim() : "Gemini";
        if (aiProvider.Equals("Gemini", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHttpClient<IForecastAiClient, GeminiForecastClient>((sp, c) =>
            {
                var o = sp.GetRequiredService<IOptions<AiOptions>>().Value.Gemini;
                c.BaseAddress = new Uri(o.BaseUrl);
                c.Timeout = TimeSpan.FromSeconds(90);
                c.DefaultRequestHeaders.Add("x-goog-api-key", o.ApiKey);
            });
        }
        else if (aiProvider.Equals("Claude", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHttpClient<IForecastAiClient, ClaudeForecastClient>((sp, c) =>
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
            services.AddHttpClient<IForecastAiClient, GroqForecastClient>((sp, c) =>
            {
                var o = sp.GetRequiredService<IOptions<AiOptions>>().Value.Groq;
                c.BaseAddress = new Uri(o.BaseUrl);
                c.Timeout = TimeSpan.FromSeconds(90);
                c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", o.ApiKey);
            });
        }
        else if (aiProvider.Equals("Ollama", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHttpClient<IForecastAiClient, OllamaForecastClient>((sp, c) =>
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
    }

    /*
     * SMTP ile hata bildirimi. Enabled=false iken notifier yine kayıtlıdır ama Notify hiçbir şey yapmaz; böylece testler ve yerel geliştirme mail ayarı olmadan çalışır. Enabled=true iken eksik ayarla uygulama başlamaz (ilk hatada sessizce mail gitmemesi yerine startup'ta görünür hata).
     */
    private static void AddEmail(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<SmtpOptions>()
            .Bind(configuration.GetSection(SmtpOptions.Section))
            .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.Host), "Smtp:Host boş olamaz.")
            .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.Username), "Smtp:Username (Gmail adresi) boş olamaz.")
            .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.Password), "Smtp:Password (Gmail Uygulama Şifresi) boş olamaz.")
            .Validate(o => !o.Enabled || o.AdminEmails.Any(a => !string.IsNullOrWhiteSpace(a)), "Smtp:AdminEmails en az bir adres içermeli.")
            .ValidateOnStart();
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        // Aynı instance hem IErrorNotifier (middleware kuyruğa yazar) hem hosted service (kuyruktan okuyup gönderir) olur.
        services.AddSingleton<EmailErrorNotifier>();
        services.AddSingleton<IErrorNotifier>(sp => sp.GetRequiredService<EmailErrorNotifier>());
        services.AddHostedService(sp => sp.GetRequiredService<EmailErrorNotifier>());
        // Uygulama istek kabul etmeye hazır olduğunda bir kez "başlatıldı" maili (Smtp:SendStartupNotification).
        services.AddHostedService<StartupNotificationService>();
    }

    /*
     * SMS (Netgsm): yöneticinin telefon doğrulaması ve SMS ile şifre kurtarma. Enabled=false iken gönderici kayıtlıdır ama her gönderim hata verir (testler SMS ayarı olmadan çalışır). Enabled=true iken eksik ayarla uygulama başlamaz.
     * Tekrar denenmez: aynı kod iki kez gitmesin, kullanıcı gerekirse yeni kod ister.
     */
    private static void AddSms(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<SmsOptions>()
            .Bind(configuration.GetSection(SmsOptions.Section))
            .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.UserCode), "Sms:UserCode boş olamaz.")
            .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.Password), "Sms:Password boş olamaz.")
            .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.Header), "Sms:Header (onaylı gönderici adı) boş olamaz.")
            .ValidateOnStart();
        services.AddHttpClient<ISmsSender, NetgsmSmsSender>((sp, c) =>
        {
            var o = sp.GetRequiredService<IOptions<SmsOptions>>().Value;
            c.BaseAddress = new Uri(o.BaseUrl);
            c.Timeout = TimeSpan.FromSeconds(Math.Max(1, o.TimeoutSeconds));
            c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{o.UserCode}:{o.Password}")));
        });
    }

    // InstanceName boş olursa Cache Temizle "*" desenine düşüp Redis'teki her şeyi silerdi; bu yüzden startup'ta doğrulanır.
    private static void AddRedis(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RedisOptions>()
            .Bind(configuration.GetSection(RedisOptions.Section))
            .Validate(o => !string.IsNullOrWhiteSpace(o.ConnectionString), "Redis:ConnectionString boş olamaz.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.InstanceName), "Redis:InstanceName boş olamaz.")
            .ValidateOnStart();

        services.AddSingleton<IConnectionMultiplexer>(sp =>
        {
            var o = sp.GetRequiredService<IOptions<RedisOptions>>().Value;
            var config = ConfigurationOptions.Parse(o.ConnectionString);
            // Redis kapalıyken uygulama çökmesin, arka planda yeniden bağlansın.
            config.AbortOnConnectFail = false;
            // Bağlantı yokken komutlar kuyrukta beklemesin, hemen hata versin (servis bunu cache miss sayar).
            config.BacklogPolicy = BacklogPolicy.FailFast;

            return ConnectionMultiplexer.Connect(config);
        });
        services.AddSingleton<IRedisCacheService, RedisCacheService>();
    }

    /*
     * Kafka ayarları ve üretici. Yayıncı (KafkaForecastPublisher), okuyucu ve DB'ye düşme (fallback) seçimi Api'dedir:
     * Kafka kapalıyken tahmin doğrudan veritabanına yazılır ve üretici hiç oluşturulmaz.
     */
    private static void AddKafka(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<KafkaOptions>()
            .Bind(configuration.GetSection(KafkaOptions.Section))
            .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.BootstrapServers), "Kafka:BootstrapServers boş olamaz.")
            .Validate(o => !o.Enabled || (!string.IsNullOrWhiteSpace(o.ForecastGeneratedTopic) && !string.IsNullOrWhiteSpace(o.ForecastGeneratedDlqTopic)
                                          && o.ForecastGeneratedTopic != o.ForecastGeneratedDlqTopic),
                "Kafka:ForecastGeneratedTopic ve Kafka:ForecastGeneratedDlqTopic dolu ve birbirinden farklı olmalı.")
            .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.PersistenceGroupId), "Kafka:PersistenceGroupId boş olamaz.")
            .Validate(o => !o.Enabled || (o.TopicPartitions >= 1 && o.TopicReplicationFactor >= 1 && o.MessageTimeoutMs > 0 && o.MaxPersistAttempts >= 1),
                "Kafka:TopicPartitions, TopicReplicationFactor, MessageTimeoutMs ve MaxPersistAttempts pozitif olmalı.")
            .ValidateOnStart();

        if (!configuration.GetValue<bool>($"{KafkaOptions.Section}:{nameof(KafkaOptions.Enabled)}"))
            return;

        // Producer thread-safe ve pahalı; uygulama boyunca tek instance. Container kapanırken dispose edilir.
        services.AddSingleton<Confluent.Kafka.IProducer<int, string>>(sp => KafkaClientFactory.CreateProducer(
            sp.GetRequiredService<IOptions<KafkaOptions>>().Value,
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("Kafka")));
    }

    /*
     * RabbitMQ ayarları ve bağlantısı (Kafka'ya alternatif). Kafka ile aynı anda açık olamaz; ikisi de kapalıysa tahminler doğrudan veritabanına yazılır.
     * Yayıncı, tüketici, DLQ ve sağlık kontrolü seçimi Api'dedir.
     */
    private static void AddRabbitMq(IServiceCollection services, IConfiguration configuration)
    {
        var kafkaEnabled = configuration.GetValue<bool>($"{KafkaOptions.Section}:{nameof(KafkaOptions.Enabled)}");
        services.AddOptions<RabbitMqOptions>()
            .Bind(configuration.GetSection(RabbitMqOptions.Section))
            .Validate(o => !o.Enabled || !kafkaEnabled, "Kafka:Enabled ve RabbitMq:Enabled aynı anda açık olamaz; mesaj kuyruğu olarak birini seçin.")
            .Validate(o => !o.Enabled || (!string.IsNullOrWhiteSpace(o.HostName) && o.Port > 0), "RabbitMq:HostName boş olamaz, Port pozitif olmalı.")
            .Validate(o => !o.Enabled || (!string.IsNullOrWhiteSpace(o.Queue) && !string.IsNullOrWhiteSpace(o.DlqQueue) && o.Queue != o.DlqQueue),
                "RabbitMq:Queue ve RabbitMq:DlqQueue dolu ve birbirinden farklı olmalı.")
            .Validate(o => !o.Enabled || (o.Prefetch >= 1 && o.PublishTimeoutMs > 0 && o.MaxPersistAttempts >= 1),
                "RabbitMq:Prefetch, PublishTimeoutMs ve MaxPersistAttempts pozitif olmalı.")
            .ValidateOnStart();

        if (!configuration.GetValue<bool>($"{RabbitMqOptions.Section}:{nameof(RabbitMqOptions.Enabled)}"))
            return;

        // Bağlantı pahalı ve thread-safe; uygulama boyunca tek instance. Container kapanırken kapatılır.
        services.AddSingleton<RabbitMqConnection>();
    }

    private static void AddExternalData(IServiceCollection services, IConfiguration configuration)
    {
        // Maç saatindeki hava (Open-Meteo, stat şehri): tahmin prompt'una girer; kapalıysa / hata olursa tahmin havasız üretilir.
        services.Configure<WeatherOptions>(configuration.GetSection(WeatherOptions.Section));
        services.AddHttpClient<IWeatherProvider, OpenMeteoWeatherProvider>()
            .AddExternalApiResilience(TimeSpan.FromSeconds(10));

        // Hakem fotoğrafı (Wikidata / Wikimedia Commons). Wikimedia, istemcinin kendini tanıtan bir User-Agent göndermesini ister.
        // Sayfa görüntülenirken çağrılır; bekleme uzamasın diye tek tekrar.
        services.AddHttpClient<IRefereePhotoProvider, WikidataRefereePhotoProvider>(c =>
                c.DefaultRequestHeaders.UserAgent.ParseAdd("MatchForecast/1.0 (https://matchforecast.online)"))
            .AddExternalApiResilience(TimeSpan.FromSeconds(8), maxRetries: 1);

        // Transfermarkt bağlantıları: API-Football => Transfermarkt eşleştirmesini reep CSV'lerinden içe aktaran iş.
        // people.csv büyük olduğu için uzun zaman aşımı; GitHub kimliksiz isteklerde User-Agent ister.
        // Dayanıklılık hattı eklenmez: elle / açılışta bir kez çalışan iş, 15 dakikalık indirme deneme zaman aşımına sığmaz.
        services.Configure<TransfermarktOptions>(configuration.GetSection(TransfermarktOptions.Section));
        services.AddHttpClient<TransfermarktImportJob>(c =>
        {
            c.Timeout = TimeSpan.FromMinutes(15);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MatchForecast/1.0");
        });
    }
}
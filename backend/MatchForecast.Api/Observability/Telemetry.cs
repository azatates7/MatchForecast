using System.Globalization;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace MatchForecast.Api.Observability;

/*
 * OpenTelemetry: izler (trace), metrikler ve uyarı / hata logları OTLP ile dışarı (Grafana Cloud) gönderilir.
 * Ayarlar yalnızca ortam değişkeninden okunur (app_settings'e kopyalanmaz; token gizlidir):
 *   OTEL_EXPORTER_OTLP_ENDPOINT   boşsa OpenTelemetry hiç eklenmez (yerel geliştirme, testler, CI etkilenmez)
 *   OTEL_EXPORTER_OTLP_HEADERS    Authorization=Basic ... (Grafana Cloud → Connections → OpenTelemetry)
 *   OTEL_EXPORTER_OTLP_PROTOCOL   http/protobuf
 *   OTEL_SERVICE_NAME             varsayılan matchforecast-api
 *   OTEL_TRACES_SAMPLER_ARG       izlerin kaydedilen oranı, 0-1 (varsayılan 1 = hepsi; trafik artınca ör. 0.1)
 * İçerik:
 * - İz: gelen istekler (/healthz hariç), giden HTTP (Gemini, Groq, API-Football, ...), EF Core sorguları (SQL metni; parametre
 *   değerleri yok), Redis komutları ve her Hangfire işi ayrı kök iz (TelemetryJobFilter).
 * - Metrik: ASP.NET Core, HttpClient, .NET runtime, Polly (dış çağrı tekrarları) ve MatchForecast (AppMetrics, ApiFootballMetrics).
 * - Log: yalnızca Warning ve üstü; NLog (dosya / konsol) aynen devam eder. LoggingMiddleware'in istek / yanıt gövdeleri
 *   Information seviyesinde olduğu için dışarı gitmez. Loglar izle ilişkilidir (trace id).
 */
public static class Telemetry
{
    public const string EndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT";
    public const string DefaultServiceName = "matchforecast-api";

    public static bool Enabled => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EndpointVariable));

    public static WebApplicationBuilder AddTelemetry(this WebApplicationBuilder builder)
    {
        if (!Enabled)
            return builder;

        var serviceName = Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME") is { Length: > 0 } name ? name : DefaultServiceName;
        var version = typeof(Telemetry).Assembly.GetName().Version?.ToString() ?? "unknown";

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r
                .AddService(serviceName, serviceVersion: version)
                .AddAttributes([new("deployment.environment.name", builder.Environment.EnvironmentName)]))
            .WithTracing(t => t
                .SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(SampleRatio())))
                .AddSource(AppMetrics.Name)
                .AddAspNetCoreInstrumentation(o =>
                {
                    o.Filter = http => !http.Request.Path.StartsWithSegments("/healthz");
                    o.RecordException = true;
                })
                .AddHttpClientInstrumentation(o => o.RecordException = true)
                .AddEntityFrameworkCoreInstrumentation()
                .AddRedisInstrumentation())
            .WithMetrics(m => m
                .AddMeter(AppMetrics.Name)
                // Dayanıklılık hattının olayları (retry, devre açıldı, zaman aşımı): resilience_polly_strategy_events_total.
                .AddMeter("Polly")
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation())
            .WithLogging(configureBuilder: null, configureOptions: o =>
            {
                o.IncludeFormattedMessage = true;
                o.IncludeScopes = false;
            })
            .UseOtlpExporter();

        // NLog dosya / konsol loglarını etkilemez: filtre yalnızca OpenTelemetry log sağlayıcısına uygulanır.
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>(category: null, LogLevel.Warning);

        return builder;
    }

    // OTEL_TRACES_SAMPLER_ARG geçersizse ya da yoksa 1 (her istek); 0-1 aralığına sıkıştırılır.
    public static double SampleRatio(string? value = null)
    {
        value ??= Environment.GetEnvironmentVariable("OTEL_TRACES_SAMPLER_ARG");

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio) ? Math.Clamp(ratio, 0, 1) : 1;
    }
}
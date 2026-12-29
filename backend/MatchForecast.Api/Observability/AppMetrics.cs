using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace MatchForecast.Api.Observability;

/*
 * Uygulamaya özel metrikler ve izler (OpenTelemetry). Meter / ActivitySource adı "MatchForecast"; Telemetry.AddTelemetry ikisini de toplar. OTel kapalıyken (OTLP endpoint yok) dinleyen olmadığı için kayıtlar boşa düşer, maliyeti yok denecek kadar azdır.
 * Etiketler bilerek az ve sınırlıdır (fikstür / kullanıcı id'si etiket değil): toplam seri sayısı birkaç yüzde kalır.
 * Kota metriği Infrastructure'da (ApiFootballMetrics), aynı meter adıyla.
 */
public static class AppMetrics
{
    public const string Name = "MatchForecast";

    public static readonly ActivitySource Source = new(Name);
    private static readonly Meter Meter = new(Name);

    // AI çağrıları saniyeler sürer (tahmin 5-40 sn, arama 10-60 sn): varsayılan kovalar (0-10000) yerine bu aralığa uygun kovalar.
    private static readonly InstrumentAdvice<double> AiBuckets = new() { HistogramBucketBoundaries = [0.5, 1, 2, 5, 10, 15, 20, 30, 45, 60, 90, 120] };
    // Hangfire işleri: saniyeler (maç öncesi yenileme) ile on dakikalar (gece analizi) arası.
    private static readonly InstrumentAdvice<double> JobBuckets = new() { HistogramBucketBoundaries = [1, 5, 15, 30, 60, 120, 300, 600, 1200, 1800, 3600] };

    private static readonly Histogram<double> AiDuration = Meter.CreateHistogram<double>("mf.ai.request.duration", "s",
        "AI çağrısının süresi (tahmin, ikinci yarı, eksik oyuncu araması)", advice: AiBuckets);
    private static readonly Counter<long> AiTokens = Meter.CreateCounter<long>("mf.ai.tokens", "{token}", "AI çağrılarında kullanılan token");
    private static readonly Counter<double> AiCost = Meter.CreateCounter<double>("mf.ai.cost", "USD", "AI çağrılarının tahmini maliyeti");
    private static readonly Counter<long> ForecastsServed = Meter.CreateCounter<long>("mf.forecast.served", "{forecast}",
        "Gösterilen tahmin: önbellekten, kayıttan ya da yeni üretilmiş");
    private static readonly Counter<long> DailyLimitHits = Meter.CreateCounter<long>("mf.forecast.daily_limit_hit", "{request}",
        "Günlük analiz hakkı dolduğu için reddedilen istek");
    private static readonly Counter<long> PushesSent = Meter.CreateCounter<long>("mf.push.sent", "{notification}",
        "Push bildirimi gönderimleri (cihaz başına)");
    private static readonly Histogram<double> JobDuration = Meter.CreateHistogram<double>("mf.job.duration", "s",
        "Hangfire işlerinin süresi", advice: JobBuckets);

    // provider: Gemini / Groq / Claude / Ollama; purpose: forecast / second-half / absences (AiUsagePurpose).
    public static void AiCall(string provider, string purpose, bool success, TimeSpan duration, int? inputTokens, int? outputTokens, decimal costUsd)
    {
        var p = new KeyValuePair<string, object?>("provider", provider.ToLowerInvariant());
        AiDuration.Record(duration.TotalSeconds, p, new("purpose", purpose), new("outcome", success ? "ok" : "error"));
        if (inputTokens is > 0)
            AiTokens.Add(inputTokens.Value, p, new("direction", "input"));

        if (outputTokens is > 0)
            AiTokens.Add(outputTokens.Value, p, new("direction", "output"));

        if (costUsd > 0)
            AiCost.Add((double)costUsd, p);
    }

    public const string FromCache = "cache", FromSaved = "saved", Generated = "generated";

    public static void ForecastServed(string source) => ForecastsServed.Add(1, new KeyValuePair<string, object?>("source", source));

    public static void DailyLimitHit() => DailyLimitHits.Add(1);

    // type: bildirim etiketinden (match-1-lineups => lineups, match-1-kickoff => kickoff, match-1-goal-2-1 => goal, test => test); result: sent / gone / failed.
    public static void PushSent(string? tag, string result) =>
        PushesSent.Add(1, new KeyValuePair<string, object?>("type", PushType(tag)), new("result", result));

    public static string PushType(string? tag) => tag switch
    {
        null => "other",
        "test" => "test",
        _ when tag.EndsWith("-lineups", StringComparison.Ordinal) => "lineups",
        _ when tag.EndsWith("-kickoff", StringComparison.Ordinal) => "kickoff",
        _ when tag.EndsWith("-halftime", StringComparison.Ordinal) => "halftime",
        _ when tag.EndsWith("-fulltime", StringComparison.Ordinal) => "fulltime",
        _ when tag.Contains("-goal-", StringComparison.Ordinal) => "goal",
        _ when tag.Contains("-red-", StringComparison.Ordinal) => "red",
        _ => "other"
    };

    // Etiket adı "job_name": Prometheus / Grafana'da "job" servisin adıdır (service.name), aynı adla çakışırdı.
    public static void JobFinished(string job, bool success, TimeSpan duration) =>
        JobDuration.Record(duration.TotalSeconds, new KeyValuePair<string, object?>("job_name", job), new("outcome", success ? "ok" : "error"));
}
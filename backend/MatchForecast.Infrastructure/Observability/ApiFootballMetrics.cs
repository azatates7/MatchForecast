using System.Diagnostics.Metrics;

namespace MatchForecast.Infrastructure.Observability;

/*
 * API-Football kota metriği (OpenTelemetry, "MatchForecast" meter'ı; Api projesindeki AppMetrics ile aynı ad, OTel ikisini
 * birlikte toplar). Kota her API-Football yanıtındaki başlıklardan ApiFootballQuotaTracker.RecordAsync ile güncellenir;
 * gauge son bilinen değeri verir, henüz yanıt gelmediyse ölçüm üretmez. OTel kapalıyken yalnızca iki alan yazılır.
 */
public static class ApiFootballMetrics
{
    private static readonly Meter Meter = new("MatchForecast");
    private static int _limit = -1;
    private static int _remaining = -1;

    static ApiFootballMetrics()
    {
        Meter.CreateObservableGauge("mf.apifootball.quota.remaining", ObserveRemaining, "{request}",
            "API-Football: günlük kotada kalan istek");
        Meter.CreateObservableGauge("mf.apifootball.quota.limit", ObserveLimit, "{request}",
            "API-Football: günlük istek kotası");
    }

    public static void Record(int limit, int remaining)
    {
        Volatile.Write(ref _limit, limit);
        Volatile.Write(ref _remaining, remaining);
    }

    private static IEnumerable<Measurement<int>> ObserveRemaining()
    {
        var value = Volatile.Read(ref _remaining);

        return value < 0 ? [] : [new Measurement<int>(value)];
    }

    private static IEnumerable<Measurement<int>> ObserveLimit()
    {
        var value = Volatile.Read(ref _limit);

        return value < 0 ? [] : [new Measurement<int>(value)];
    }
}
using System.Diagnostics.Metrics;
using MatchForecast.Api.Observability;
using MatchForecast.Infrastructure.Observability;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;

namespace MatchForecast.Tests;

// OpenTelemetry: kapalıyken hiçbir şey eklenmez; uygulamaya özel metrikler doğru ad ve etiketlerle kaydedilir.
public class ObservabilityTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private sealed record Recorded(string Instrument, double Value, Dictionary<string, object?> Tags);

    // "MatchForecast" meter'ındaki ölçümleri toplar (aynı süreçteki diğer testlerin ölçümleri de gelebilir; filtreyle aranır).
    private static (MeterListener Listener, List<Recorded> Items) Listen()
    {
        var items = new List<Recorded>();
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == AppMetrics.Name)
                    l.EnableMeasurementEvents(instrument);
            }
        };
        void Add(Instrument i, double v, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var dict = new Dictionary<string, object?>();
            foreach (var t in tags)
                dict[t.Key] = t.Value;
            lock (items)
                items.Add(new Recorded(i.Name, v, dict));
        }
        listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Add(i, v, tags));
        listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Add(i, v, tags));
        listener.SetMeasurementEventCallback<int>((i, v, tags, _) => Add(i, v, tags));
        listener.Start();

        return (listener, items);
    }

    [Fact]
    public void TelemetryIsOff_WhenNoOtlpEndpoint()
    {
        Assert.False(Telemetry.Enabled);
        // WithTestJwt: test ayarları (SMTP kapalı, InMemory DB…); çıplak factory gerçek ayarlarla açılıp SMTP doğrulamasına takılır.
        Assert.Null(factory.WithTestJwt().Services.GetService<TracerProvider>());
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("0.1", 0.1)]
    [InlineData("abc", 1)]
    [InlineData("5", 1)]
    [InlineData("-1", 0)]
    public void SampleRatio_IsParsedAndClamped(string? value, double expected)
    {
        Assert.Equal(expected, Telemetry.SampleRatio(value ?? ""));
    }

    [Theory]
    [InlineData("match-900-lineups", "lineups")]
    [InlineData("match-900-kickoff", "kickoff")]
    [InlineData("match-900-goal-2-1", "goal")]
    [InlineData("match-900-red-1", "red")]
    [InlineData("match-900-halftime", "halftime")]
    [InlineData("match-900-fulltime", "fulltime")]
    [InlineData("test", "test")]
    [InlineData(null, "other")]
    [InlineData("something", "other")]
    public void PushType_ComesFromTheNotificationTag(string? tag, string expected)
    {
        Assert.Equal(expected, AppMetrics.PushType(tag));
    }

    [Fact]
    public void AiCall_RecordsDurationTokensAndCost_WithLowCardinalityTags()
    {
        var (listener, items) = Listen();
        using (listener)
            AppMetrics.AiCall("Gemini", "forecast-test", success: true, TimeSpan.FromSeconds(12.5), 1200, 800, 0.0042m);

        List<Recorded> mine;
        lock (items)
            mine = items.Where(x => Equals(x.Tags.GetValueOrDefault("provider"), "gemini")
                                    && (x.Instrument != "mf.ai.request.duration" || Equals(x.Tags["purpose"], "forecast-test"))).ToList();
        var duration = Assert.Single(mine, x => x.Instrument == "mf.ai.request.duration");
        Assert.Equal(12.5, duration.Value);
        Assert.Equal("ok", duration.Tags["outcome"]);
        Assert.Contains(mine, x => x.Instrument == "mf.ai.tokens" && Equals(x.Tags["direction"], "input") && x.Value == 1200);
        Assert.Contains(mine, x => x.Instrument == "mf.ai.tokens" && Equals(x.Tags["direction"], "output") && x.Value == 800);
        Assert.Contains(mine, x => x.Instrument == "mf.ai.cost" && Math.Abs(x.Value - 0.0042) < 1e-9);
    }

    [Fact]
    public void PushJobAndForecastCounters_AreRecorded()
    {
        var (listener, items) = Listen();
        using (listener)
        {
            AppMetrics.PushSent("match-1-kickoff", "gone");
            AppMetrics.JobFinished("ObservabilityTestJob", success: false, TimeSpan.FromMinutes(2));
            AppMetrics.ForecastServed(AppMetrics.Generated);
        }

        lock (items)
        {
            Assert.Contains(items, x => x.Instrument == "mf.push.sent" && Equals(x.Tags["type"], "kickoff") && Equals(x.Tags["result"], "gone"));
            Assert.Contains(items, x => x.Instrument == "mf.job.duration" && Equals(x.Tags["job_name"], "ObservabilityTestJob")
                                        && Equals(x.Tags["outcome"], "error") && x.Value == 120);
            Assert.Contains(items, x => x.Instrument == "mf.forecast.served" && Equals(x.Tags["source"], "generated"));
        }
    }

    [Fact]
    public void ApiFootballQuota_IsObservedAsGauge()
    {
        ApiFootballMetrics.Record(7500, 6120);
        var (listener, items) = Listen();
        using (listener)
            listener.RecordObservableInstruments();

        lock (items)
        {
            Assert.Contains(items, x => x.Instrument == "mf.apifootball.quota.remaining" && x.Value == 6120);
            Assert.Contains(items, x => x.Instrument == "mf.apifootball.quota.limit" && x.Value == 7500);
        }
    }
}
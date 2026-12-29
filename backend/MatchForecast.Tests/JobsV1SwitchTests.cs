using Hangfire;
using Hangfire.InMemory;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Settings;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MatchForecast.Tests;

// JobsV1:* anahtarları: iş v2'ye (Java) geçince yalnızca o iş kapanmalı, ayar yoksa hepsi çalışmalı.
public class JobsV1SwitchTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly string[] Switchable =
        ["ResultSettlementWorker", "FixtureCalendarWorker", "FavoriteNotificationWorker", "TokenCleanUpWorker", "ForecastRequestRetentionWorker"];

    [Theory]
    [InlineData(null)]
    [InlineData("ResultSettlement", "ResultSettlementWorker")]
    [InlineData("FixtureCalendar", "FixtureCalendarWorker")]
    [InlineData("FavoriteNotifications", "FavoriteNotificationWorker")]
    [InlineData("Cleanup", "TokenCleanUpWorker", "ForecastRequestRetentionWorker")]
    public void Switch_TurnsOffOnlyItsOwnWorkers(string? key, params string[] stopped)
    {
        using var host = factory.WithTestJwt().WithWebHostBuilder(builder =>
        {
            if (key is not null)
                builder.UseSetting($"JobsV1:{key}", "false");
        });

        var running = host.Services.GetServices<IHostedService>().Select(x => x.GetType().Name).ToHashSet();

        Assert.Equal(Switchable.Except(stopped).Order(), Switchable.Where(running.Contains).Order());
    }

    // Veritabanında kapalı kalan gece analizi ve sağlık izleme ortamdan açılabilmeli; anahtar yoksa veritabanındaki değer geçerli.
    [Theory]
    [InlineData("true", "True")]
    [InlineData("", "false")]
    [InlineData(null, "false")]
    public void ApplyJobSwitches_OverridesDatabaseValue_OnlyWhenSet(string? value, string expected)
    {
        var configuration = new ConfigurationManager();
        configuration["JobsV1:DailyForecast"] = value;
        configuration["JobsV1:HealthMonitor"] = value;
        configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["DailyForecast:Enabled"] = "false", ["HealthMonitor:Enabled"] = "false" });

        DatabaseSettings.ApplyJobSwitches(configuration);

        Assert.Equal((bool.Parse(expected), bool.Parse(expected)),
            (configuration.GetValue<bool>("DailyForecast:Enabled"), configuration.GetValue<bool>("HealthMonitor:Enabled")));
    }

    // İşler Java'dayken panelden değişen saatler: açılışta eski saatin Hangfire kaydı silinmeli.
    [Fact]
    public void Register_RemovesTimesThatAreNoLongerConfigured()
    {
        using var storage = new InMemoryStorage();
        var jobs = new RecurringJobManager(storage);
        DailyForecastSchedule.Register(jobs, storage, new DailyForecastOptions { Times = "23:45,12:15" });

        DailyForecastSchedule.Register(jobs, storage, new DailyForecastOptions { Times = "23:45" });

        Assert.Equal(["daily-forecasts-2345"], DailyForecastSchedule.ReadJobs(storage).Select(x => x.Id));
    }
}

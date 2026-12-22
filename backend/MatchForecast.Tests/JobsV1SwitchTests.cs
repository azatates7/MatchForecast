using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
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
}

using MatchForecast.Api.Services.Forecast;
using MatchForecast.Common.Enums;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MatchForecast.Tests;

// Redis kesintisinde günlük maç sınırı işlem kaydından (forecast_requests) sayılır.
public class ForecastDailyLimitTests
{
    private static readonly DateOnly Today = new(2026, 12, 4);

    private static AppDbContext Db()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        void Add(string user, int fixture, DateTime at, ForecastRequestKind kind) => db.ForecastRequests.Add(new ForecastRequest
        {
            UniqueId = Guid.NewGuid(), InitiatedBy = user, FixtureId = fixture, RequestedAt = at, MatchStartDate = at, Kind = kind
        });
        var today = Today.ToDateTime(new TimeOnly(10, 0));
        Add("ali", 1, today, ForecastRequestKind.View);        // popüler maç, önbellekten görüntülendi: sayılır
        Add("ali", 1, today.AddHours(1), ForecastRequestKind.View); // aynı maç ikinci kez: tek sayılır
        Add("ali", 2, today, ForecastRequestKind.Generated);
        Add("ali", 3, today.AddDays(-1), ForecastRequestKind.View); // dün: sayılmaz
        Add("scheduler", 4, today, ForecastRequestKind.Generated);  // gece işi: kullanıcıya sayılmaz
        Add("veli", 5, today, ForecastRequestKind.View);
        db.SaveChanges();

        return db;
    }

    [Fact]
    public async Task CanOpenFromLog_CountsDistinctMatchesOfTheUserToday()
    {
        await using var db = Db();

        // ali bugün 2 farklı maç açtı (1, 2). Sınır 2: yeni maç açılamaz, açtıkları tekrar açılır.
        Assert.False(await ForecastDailyLimit.CanOpenFromLogAsync(db, "ali", 9, limit: 2, Today, CancellationToken.None));
        Assert.True(await ForecastDailyLimit.CanOpenFromLogAsync(db, "ali", 1, limit: 2, Today, CancellationToken.None));
        // Sınır 3: bir hak daha var.
        Assert.True(await ForecastDailyLimit.CanOpenFromLogAsync(db, "ali", 9, limit: 3, Today, CancellationToken.None));
        // Başka kullanıcının kayıtları ve iş kayıtları sayılmaz.
        Assert.True(await ForecastDailyLimit.CanOpenFromLogAsync(db, "veli", 9, limit: 2, Today, CancellationToken.None));
    }
}
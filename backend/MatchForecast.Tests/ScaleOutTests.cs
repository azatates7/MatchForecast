using System.Threading.RateLimiting;
using MatchForecast.Api.Services.Locks;
using MatchForecast.Api.Services.RateLimiting;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.Redis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace MatchForecast.Tests;

// Birden fazla API örneği ve Redis kesintisi: Redis'te ortak rate limit sayacı, Redis yokken veritabanı kilidi.
public class ScaleOutTests
{
    // Redis'e ulaşılamıyor: AcquireLockAsync fail-open (Acquired, Token yok), sayaç null.
    private static Mock<IRedisCacheService> RedisDown()
    {
        var cache = new Mock<IRedisCacheService>();
        cache.Setup(c => c.AcquireLockAsync(It.IsAny<string>(), It.IsAny<TimeSpan>())).ReturnsAsync(LockHandle.Unavailable);
        cache.Setup(c => c.IncrementWindowAsync(It.IsAny<string>(), It.IsAny<TimeSpan>()))
            .ReturnsAsync(((long Count, TimeSpan Remaining)?)null);

        return cache;
    }

    private static IServiceScopeFactory Database(string name) =>
        new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name))
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();

    [Fact]
    public async Task DistributedLock_UsesDatabase_WhenRedisIsDown()
    {
        var locks = new DistributedLock(RedisDown().Object, Database(Guid.NewGuid().ToString()));

        var first = await locks.AcquireAsync("jobs:test", TimeSpan.FromMinutes(5), failOpen: false);
        var second = await locks.AcquireAsync("jobs:test", TimeSpan.FromMinutes(5), failOpen: false);

        Assert.True(first.Acquired);
        Assert.Equal(LockStore.Database, first.Store);
        Assert.False(second.Acquired); // başka örnek / tarama aynı kilidi alamaz

        await locks.ReleaseAsync("jobs:test", first);
        Assert.True((await locks.AcquireAsync("jobs:test", TimeSpan.FromMinutes(5), failOpen: false)).Acquired);
    }

    [Fact]
    public async Task DistributedLock_TakesOverExpiredDatabaseLock()
    {
        var locks = new DistributedLock(RedisDown().Object, Database(Guid.NewGuid().ToString()));

        Assert.True((await locks.AcquireAsync("jobs:expired", TimeSpan.Zero, failOpen: false)).Acquired);
        // Sahibi çöktü, süre doldu: kilit devralınır.
        Assert.True((await locks.AcquireAsync("jobs:expired", TimeSpan.FromMinutes(5), failOpen: false)).Acquired);
    }

    [Fact]
    public async Task DistributedLock_WithoutRedisOrDatabase_FollowsFailOpen()
    {
        var locks = new DistributedLock(RedisDown().Object, scopes: null);

        Assert.True((await locks.AcquireAsync("forecast:lock:1", TimeSpan.FromMinutes(5), failOpen: true)).Acquired);
        Assert.False((await locks.AcquireAsync("jobs:pre-match:running", TimeSpan.FromMinutes(5), failOpen: false)).Acquired);
    }

    [Fact]
    public async Task DistributedLock_UsesRedis_WhenAvailable()
    {
        var cache = new InMemoryRedisCacheService();
        var locks = new DistributedLock(cache, Database(Guid.NewGuid().ToString()));

        var lease = await locks.AcquireAsync("jobs:redis", TimeSpan.FromMinutes(5), failOpen: false);

        Assert.Equal(LockStore.Redis, lease.Store);
        Assert.True(await cache.ExistsAsync("jobs:redis"));
        await locks.ReleaseAsync("jobs:redis", lease);
        Assert.False(await cache.ExistsAsync("jobs:redis"));
    }

    // İki limiter örneği aynı Redis sayacını paylaşır (iki API örneği gibi): limit toplamda uygulanır.
    [Fact]
    public async Task RedisRateLimiter_CountsAcrossInstances_AndReturnsRetryAfter()
    {
        var cache = new InMemoryRedisCacheService();
        using var a = new RedisFixedWindowRateLimiter(cache, "token:1.2.3.4", 2, TimeSpan.FromMinutes(1));
        using var b = new RedisFixedWindowRateLimiter(cache, "token:1.2.3.4", 2, TimeSpan.FromMinutes(1));

        Assert.True((await a.AcquireAsync()).IsAcquired);
        Assert.True((await b.AcquireAsync()).IsAcquired);
        var rejected = await a.AcquireAsync();

        Assert.False(rejected.IsAcquired);
        Assert.True(rejected.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter));
        Assert.True(retryAfter > TimeSpan.Zero);
    }

    // Middleware önce AttemptAcquire dener; "alınamadı" dönmesi reddetmez, AcquireAsync'e geçirir.
    [Fact]
    public void RedisRateLimiter_AttemptAcquire_DefersToAsyncPath()
    {
        using var limiter = new RedisFixedWindowRateLimiter(new InMemoryRedisCacheService(), "k", 5, TimeSpan.FromMinutes(1));

        Assert.False(limiter.AttemptAcquire().IsAcquired);
    }

    [Fact]
    public async Task RedisRateLimiter_FallsBackToInProcessWindow_WhenRedisIsDown()
    {
        using var limiter = new RedisFixedWindowRateLimiter(RedisDown().Object, "ai:user:1", 2, TimeSpan.FromMinutes(1));

        Assert.True((await limiter.AcquireAsync()).IsAcquired);
        Assert.True((await limiter.AcquireAsync()).IsAcquired);
        Assert.False((await limiter.AcquireAsync()).IsAcquired);
    }

    [Fact]
    public async Task Cleanup_RemovesExpiredPendingRegistrationsAndLocks()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var now = DateTime.Now;
        await using (var db = new AppDbContext(options))
        {
            db.PendingRegistrations.AddRange(
                new PendingRegistration { Email = "old@test.local", ExpiresAt = now.AddMinutes(-1) },
                new PendingRegistration { Email = "new@test.local", ExpiresAt = now.AddMinutes(3) });
            db.Locks.AddRange(
                new LockEntry { Key = "old", Token = "a", ExpiresAt = now.AddMinutes(-1) },
                new LockEntry { Key = "new", Token = "b", ExpiresAt = now.AddMinutes(5) });
            await db.SaveChangesAsync();
        }

        await using var check = new AppDbContext(options);
        var (registrations, locks) = await TokenCleanUpWorker.CleanupTransientAsync(check, now, CancellationToken.None);

        Assert.Equal((1, 1), (registrations, locks));
        Assert.Equal("new@test.local", Assert.Single(check.PendingRegistrations).Email);
        Assert.Equal("new", Assert.Single(check.Locks).Key);
    }
}
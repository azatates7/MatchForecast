using System.Threading.RateLimiting;
using MatchForecast.Infrastructure.Redis;

namespace MatchForecast.Api.Services.RateLimiting;

/*
 * Sayacı Redis'te tutulan sabit pencereli rate limiter. API birden fazla örnekle çalışsa da limit tüm örneklerde ortak
 * sayılır (bellek içi FixedWindowRateLimiter her örnekte ayrı sayardı).
 * - ASP.NET Core rate limiting middleware önce eşzamanlı AttemptAcquire'ı dener, alınamazsa AcquireAsync'e geçer
 *   (reddetmez). Redis isteği eşzamanlı yapılmasın diye AttemptAcquire her zaman "alınamadı" döner; asıl sayım
 *   AcquireAsync'te yapılır.
 * - Redis'e ulaşılamazsa o partition için bellek içi sabit pencereye (fallback) düşülür: limit kesinti boyunca örnek
 *   başına uygulanır, istekler engellenmez (fail-open).
 * - Reddedilen kiralamada RetryAfter = pencerenin kalan süresi (Retry-After header'ı için).
 */
public sealed class RedisFixedWindowRateLimiter(
    IRedisCacheService cache, string key, int permitLimit, TimeSpan window) : RateLimiter
{
    private readonly FixedWindowRateLimiter _fallback = new(new FixedWindowRateLimiterOptions
    {
        PermitLimit = permitLimit,
        Window = window,
        QueueLimit = 0
    });

    // Partition boşta sayılırsa bellekten atılır ve gerektiğinde yeniden oluşturulur; sayaç Redis'te kaldığı için kayıp yok.
    public override TimeSpan? IdleDuration => _fallback.IdleDuration;

    public override RateLimiterStatistics? GetStatistics() => _fallback.GetStatistics();

    protected override RateLimitLease AttemptAcquireCore(int permitCount) => Lease.NotAcquired;

    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken)
    {
        if (permitCount == 0)
            return Lease.Acquired;

        var counter = await cache.IncrementWindowAsync(key, window);
        if (counter is null)
            return await _fallback.AcquireAsync(permitCount, cancellationToken);

        return counter.Value.Count <= permitLimit ? Lease.Acquired : new Lease(false, counter.Value.Remaining);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _fallback.Dispose();

        base.Dispose(disposing);
    }

    private sealed class Lease(bool acquired, TimeSpan? retryAfter) : RateLimitLease
    {
        public static readonly Lease Acquired = new(true, null);
        public static readonly Lease NotAcquired = new(false, null);

        public override bool IsAcquired => acquired;

        public override IEnumerable<string> MetadataNames =>
            retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            if (retryAfter is { } value && metadataName == MetadataName.RetryAfter.Name)
            {
                metadata = value;

                return true;
            }

            metadata = null;

            return false;
        }
    }
}
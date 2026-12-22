using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.Redis;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Services.Locks;

// Kilidin nerede tutulduğu: bırakırken aynı yere gidilir. None: kilitsiz devam (fail-open) ya da alınamadı.
public enum LockStore { None, Redis, Database }

public readonly record struct LockLease(bool Acquired, string? Token, LockStore Store)
{
    public static readonly LockLease Busy = new(false, null, LockStore.None);
    public static readonly LockLease Unlocked = new(true, null, LockStore.None);
}

/*
 * Örnekler arası kilit: önce Redis (SET NX PX, sahipli); Redis'e ulaşılamazsa veritabanı (distributed_locks).
 * - İşlerin tek çalışma kilitleri (maç öncesi yenileme, ikinci yarı işi, girişte ısıtma) ve "bu maç işlendi" işaretleri Redis kesintisinde de çalışır; önceden kesintide bu işler atlanıyordu.
 * - failOpen: Redis'e de veritabanına da ulaşılamazsa true => kilitsiz devam (maç üretim kilidi; üretim engellenmesin), false => alınamadı (iş atlanır; aynı işin tekrar tekrar yapılmasındansa yapılmaması tercih edilir).
 * - Veritabanı kilidi EF ile yazılır (testlerdeki bellek içi sağlayıcıda da çalışır): satır yoksa eklenir (aynı anda iki ekleme => anahtar çakışması), süresi dolmuşsa devralınır (Token eşzamanlılık belirteci => ikinci devralma reddedilir).
 * - scopes null ise yalnızca Redis kullanılır (birim testlerinde doğrudan oluşturulan servisler için).
 */
public sealed class DistributedLock(IRedisCacheService cache, IServiceScopeFactory? scopes, ILogger<DistributedLock>? logger = null, TimeProvider? clock = null)
{
    // Saat tek yerden (DI: TimeProvider.System); testlerde doğrudan oluşturulursa sistem saati.
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<LockLease> AcquireAsync(string key, TimeSpan ttl, bool failOpen, CancellationToken cancellationToken = default)
    {
        var redis = await cache.AcquireLockAsync(key, ttl);
        if (!redis.Acquired)
            return LockLease.Busy;

        if (redis.Token is not null)
            return new LockLease(true, redis.Token, LockStore.Redis);

        // Redis'e ulaşılamadı (AcquireLockAsync fail-open döndü): veritabanı kilidi.
        if (scopes is null)
            return failOpen ? LockLease.Unlocked : LockLease.Busy;

        try
        {
            var token = await TryDatabaseAsync(key, ttl, cancellationToken);

            return token is null ? LockLease.Busy : new LockLease(true, token, LockStore.Database);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "Database lock for {Key} could not be taken (Redis is unavailable too).", key);

            return failOpen ? LockLease.Unlocked : LockLease.Busy;
        }
    }

    // Kilidi yalnızca hâlâ bu kiralamanınsa bırakır. Hata yutulur: kilit süresi dolunca kendiliğinden düşer.
    public async Task ReleaseAsync(string key, LockLease lease)
    {
        if (!lease.Acquired || lease.Token is null)
            return;

        if (lease.Store == LockStore.Redis)
        {
            await cache.ReleaseLockAsync(key, lease.Token);

            return;
        }

        if (scopes is null)
            return;

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.Locks.FirstOrDefaultAsync(x => x.Key == key && x.Token == lease.Token);
            if (row is null)
                return;

            db.Locks.Remove(row);
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Database lock {Key} could not be released; it expires by itself.", key);
        }
    }

    // Alınırsa token, kilit başkasındaysa null. Veritabanına ulaşılamazsa exception.
    private async Task<string?> TryDatabaseAsync(string key, TimeSpan ttl, CancellationToken cancellationToken)
    {
        await using var scope = scopes!.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = _clock.GetLocalNow().DateTime;
        var token = Guid.NewGuid().ToString("N");

        var row = await db.Locks.FirstOrDefaultAsync(x => x.Key == key, cancellationToken);
        if (row is null)
            db.Locks.Add(new LockEntry { Key = key, Token = token, ExpiresAt = now + ttl });
        else if (row.ExpiresAt <= now)
        {
            row.Token = token;
            row.ExpiresAt = now + ttl;
        }
        else
            return null;

        try
        {
            await db.SaveChangesAsync(cancellationToken);

            return token;
        }
        catch (DbUpdateException)
        {
            // Aynı anda başka bir örnek ekledi (anahtar çakışması) ya da süresi dolanı devraldı (eşzamanlılık belirteci).
            return null;
        }
    }
}
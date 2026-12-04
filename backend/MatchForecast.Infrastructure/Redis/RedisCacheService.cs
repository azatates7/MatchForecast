using System.Text.Json;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Models.Common;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace MatchForecast.Infrastructure.Redis;

public interface IRedisCacheService
{
    Task<T?> GetAsync<T>(string key);

    Task SetAsync<T>(string key, T value, TimeSpan? expiration = null);

    Task RemoveAsync(string key);

    Task<bool> ExistsAsync(string key);

    // Anahtar yoksa oluşturur ve true döner (SET NX + süre); varsa veya Redis'e ulaşılamazsa false. Basit dağıtık kilit için.
    Task<bool> TryLockAsync(string key, TimeSpan ttl);

    // Kümede üye var mı ve kümede kaç üye var (SISMEMBER + SCARD). Redis'e ulaşılamazsa null.
    Task<(bool Contains, long Count)?> SetInfoAsync(string key, string member);

    // Kümeye üye ekler ve anahtarın süresini ayarlar (SADD + EXPIRE). Hata yutulur (loglanır).
    Task SetAddAsync(string key, string member, TimeSpan ttl);

    // Uygulamanın önekiyle (Redis:InstanceName) başlayan tüm key'leri siler, silinen key sayısını döner.
    Task<long> ClearAsync();
}

// Okuma/yazma hataları (Redis kapalı, timeout, bozuk JSON) cache miss sayılır; böylece Redis düşse de API kaynaktan cevap vermeye devam eder.
public sealed class RedisCacheService(
    IConnectionMultiplexer connection,
    IOptions<RedisOptions> options,
    ILogger<RedisCacheService> logger) : IRedisCacheService
{
    private const int ScanPageSize = 500;
    private readonly RedisOptions _opt = options.Value;

    private IDatabase Database => connection.GetDatabase();

    public async Task<T?> GetAsync<T>(string key)
    {
        try
        {
            var value = await Database.StringGetAsync(Prefixed(key));
            return value.HasValue ? JsonSerializer.Deserialize<T>(value.ToString()) : default;
        }
        catch (Exception ex) when (IsCacheFailure(ex))
        {
            logger.LogWarning(ex, "Redis read failed for key {Key}; falling back to source.", key);
            return default;
        }
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan? expiration = null)
    {
        try
        {
            var ttl = expiration ?? TimeSpan.FromMinutes(_opt.CacheMinutes);
            await Database.StringSetAsync(Prefixed(key), JsonSerializer.Serialize(value), new Expiration(ttl));
        }
        catch (Exception ex) when (IsCacheFailure(ex))
        {
            logger.LogWarning(ex, "Redis write failed for key {Key}; result is returned without caching.", key);
        }
    }

    // Silme işlemleri hata yutmaz: kullanıcı silme istediyse başarısızlığı görmeli.
    public async Task RemoveAsync(string key) =>
        await Database.KeyDeleteAsync(Prefixed(key));

    public async Task<bool> ExistsAsync(string key)
    {
        try
        {
            return await Database.KeyExistsAsync(Prefixed(key));
        }
        catch (Exception ex) when (IsCacheFailure(ex))
        {
            logger.LogWarning(ex, "Redis exists check failed for key {Key}.", key);
            return false;
        }
    }

    public async Task<bool> TryLockAsync(string key, TimeSpan ttl)
    {
        try
        {
            return await Database.StringSetAsync(Prefixed(key), "1", new Expiration(ttl), When.NotExists);
        }
        catch (Exception ex) when (IsCacheFailure(ex))
        {
            logger.LogWarning(ex, "Redis lock failed for key {Key}.", key);
            return false;
        }
    }

    public async Task<(bool Contains, long Count)?> SetInfoAsync(string key, string member)
    {
        try
        {
            var db = Database;
            var contains = db.SetContainsAsync(Prefixed(key), member);
            var count = db.SetLengthAsync(Prefixed(key));
            return (await contains, await count);
        }
        catch (Exception ex) when (IsCacheFailure(ex))
        {
            logger.LogWarning(ex, "Redis set read failed for key {Key}.", key);
            return null;
        }
    }

    public async Task SetAddAsync(string key, string member, TimeSpan ttl)
    {
        try
        {
            var db = Database;
            await db.SetAddAsync(Prefixed(key), member);
            await db.KeyExpireAsync(Prefixed(key), ttl);
        }
        catch (Exception ex) when (IsCacheFailure(ex))
        {
            logger.LogWarning(ex, "Redis set write failed for key {Key}.", key);
        }
    }

    public async Task<long> ClearAsync()
    {
        var database = Database;
        var pattern = $"{_opt.InstanceName}*";
        var primaries = connection.GetEndPoints()
            .Select(e => connection.GetServer(e))
            .Where(s => s.IsConnected && !s.IsReplica)
            .ToList();

        if (primaries.Count == 0)
        {
            logger.LogError("Cache clear failed: no connected Redis primary.");
            throw new ForecastException(Lang.T("Redis'e bağlanılamadı, önbellek temizlenemedi.", "Could not connect to Redis; the cache was not cleared."), StatusCodes.Status503ServiceUnavailable);
        }

        long deleted = 0;
        foreach (var server in primaries)
        {
            // KEYS yerine SCAN (KeysAsync sayfalı çalışır) kullanılır; Redis'i bloklamaz ve allowAdmin gerektirmez.
            var batch = new List<RedisKey>(ScanPageSize);
            await foreach (var key in server.KeysAsync(database.Database, pattern, ScanPageSize))
            {
                batch.Add(key);
                if (batch.Count < ScanPageSize) continue;
                deleted += await database.KeyDeleteAsync(batch.ToArray());
                batch.Clear();
            }

            if (batch.Count > 0)
                deleted += await database.KeyDeleteAsync(batch.ToArray());
        }

        logger.LogInformation("Cache cleared: {Count} keys deleted with pattern {Pattern}.", deleted, pattern);
        return deleted;
    }

    private string Prefixed(string key) => _opt.InstanceName + key;

    private static bool IsCacheFailure(Exception ex) =>
        ex is RedisException or RedisTimeoutException or JsonException;
}
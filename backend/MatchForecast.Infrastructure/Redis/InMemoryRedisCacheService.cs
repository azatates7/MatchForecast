using System.Collections.Concurrent;
using System.Text.Json;

namespace MatchForecast.Infrastructure.Redis;

// Testlerde gerçek Redis yerine kullanılır; değerleri JSON olarak sakladığı için serileştirme davranışı Redis ile aynıdır (TTL uygulanmaz).
public sealed class InMemoryRedisCacheService : IRedisCacheService
{
    private readonly ConcurrentDictionary<string, string> _store = new();
    private readonly Dictionary<string, HashSet<string>> _sets = new();
    // Rate limit sayaçları (pencere süresi uygulanır); ClearAsync silmez, gerçek Redis'teki ayrı önek gibi.
    private readonly Dictionary<string, (long Count, DateTimeOffset ResetAt)> _windows = new();

    public Task<T?> GetAsync<T>(string key) =>
        Task.FromResult(_store.TryGetValue(key, out var json) ? JsonSerializer.Deserialize<T>(json) : default);

    public Task SetAsync<T>(string key, T value, TimeSpan? expiration = null)
    {
        _store[key] = JsonSerializer.Serialize(value);

        return Task.CompletedTask;
    }

    public Task RemoveAsync(string key)
    {
        _store.TryRemove(key, out _);

        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string key) => Task.FromResult(_store.ContainsKey(key));

    // TTL uygulanmaz: kilit ancak RemoveAsync / ClearAsync ile kalkar.
    public Task<bool> TryLockAsync(string key, TimeSpan ttl) => Task.FromResult(_store.TryAdd(key, "\"1\""));

    public Task<LockHandle> AcquireLockAsync(string key, TimeSpan ttl)
    {
        var token = Guid.NewGuid().ToString("N");

        return Task.FromResult(_store.TryAdd(key, JsonSerializer.Serialize(token)) ? new LockHandle(true, token) : LockHandle.Busy);
    }

    public Task ReleaseLockAsync(string key, string token)
    {
        _store.TryRemove(new KeyValuePair<string, string>(key, JsonSerializer.Serialize(token)));

        return Task.CompletedTask;
    }

    public Task<(bool Contains, long Count)?> SetInfoAsync(string key, string member)
    {
        lock (_sets)
        {
            (bool Contains, long Count)? info = _sets.TryGetValue(key, out var set) ? (set.Contains(member), (long)set.Count) : (false, 0L);

            return Task.FromResult(info);
        }
    }

    public Task SetAddAsync(string key, string member, TimeSpan ttl)
    {
        lock (_sets)
        {
            if (!_sets.TryGetValue(key, out var set))
                _sets[key] = set = new HashSet<string>();

            set.Add(member);
        }

        return Task.CompletedTask;
    }

    public Task<(long Count, TimeSpan Remaining)?> IncrementWindowAsync(string key, TimeSpan window)
    {
        lock (_windows)
        {
            var now = DateTimeOffset.UtcNow;
            var entry = _windows.TryGetValue(key, out var e) && e.ResetAt > now ? e : (0, now + window);
            _windows[key] = entry = (entry.Count + 1, entry.ResetAt);

            return Task.FromResult<(long Count, TimeSpan Remaining)?>((entry.Count, entry.ResetAt - now));
        }
    }

    public Task<long> RemoveByPrefixAsync(IReadOnlyCollection<string> prefixes) =>
        Task.FromResult((long)_store.Keys.Where(k => prefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal))).ToList().Count(k => _store.TryRemove(k, out _)));

    public Task<long> ClearAsync()
    {
        long count = _store.Count + _sets.Count;
        _store.Clear();
        lock (_sets) _sets.Clear();

        return Task.FromResult(count);
    }
}
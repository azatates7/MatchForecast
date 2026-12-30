using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Redis;
using Microsoft.Extensions.Options;

namespace MatchForecast.Infrastructure.FootballSource;

/// <summary>
/// Bzzoiro'dan veri alınamadı (anahtar geçersiz, kota doldu, sunucu hatası).
/// </summary>
/// <param name="message">Hata metni.</param>
/// <param name="statusCode">HTTP durum kodu; bağlantı kurulamadıysa null.</param>
public sealed class BzzoiroException(string message, HttpStatusCode? statusCode = null) : Exception(message)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;
}

/*
 * Bzzoiro futbol API'si (v2, https://sports.bzzoiro.com/docs/football/). Anahtar "Authorization: Token" başlığıyla gider ve hiçbir yerde loglanmaz.
 * Kısa süreli cevaplar bellekte, seyrek değişenler (1 saat ve üstü) Redis'te tutulur: ücretsiz planda günde 7.500 istek var.
 */
public sealed partial class BzzoiroClient(IHttpClientFactory clients, IRedisCacheService cache, FootballSources sources, IOptions<OddsProviderOptions> options,
    TimeProvider clock)
{
    public const string HttpClientName = "bzzoiro";
    private const int PageSize = 200;
    private const int MaxMemoryEntries = 1000;
    private static readonly TimeSpan SharedCacheFrom = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, (DateTimeOffset Until, string Body)> _memory = new();
    private volatile Quota? _quota;

    public sealed record Quota(int Limit, int Remaining, DateTimeOffset At);

    // Son cevaptaki günlük kota; ücretli planda başlık gelmez, null kalır.
    public Quota? LastQuota => _quota;

    /// <summary>
    /// Tek kaynağı okur.
    /// </summary>
    /// <param name="path">v2 altındaki yol ve sorgu (ör. "events/123/").</param>
    /// <param name="ttl">Önbellek süresi.</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Cevap; kayıt yoksa (404) null.</returns>
    public async Task<JsonObject?> GetAsync(string path, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var body = await CachedAsync(path);
        if (body is null)
        {
            body = await SendAsync(path, sources.BzzoiroKey, cancellationToken) ?? "";
            await StoreAsync(path, body, ttl);
        }

        return body.Length == 0 ? null : JsonNode.Parse(body) as JsonObject;
    }

    /// <summary>
    /// Sayfalı listeyi sonuna kadar okur.
    /// </summary>
    /// <param name="path">Yol ve sorgu; limit / offset eklenmeden.</param>
    /// <param name="ttl">Önbellek süresi.</param>
    /// <param name="maxPages">En çok sayfa (200 kayıt).</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Kayıtlar.</returns>
    public async Task<List<JsonObject>> GetAllAsync(string path, TimeSpan ttl, int maxPages, CancellationToken cancellationToken)
    {
        var items = new List<JsonObject>();
        for (var page = 0; page < maxPages; page++)
        {
            var separator = path.Contains('?') ? '&' : '?';
            var doc = await GetAsync($"{path}{separator}limit={PageSize}&offset={page * PageSize}", ttl, cancellationToken);
            var results = doc?["results"] as JsonArray;
            if (results is null)
                break;

            items.AddRange(results.OfType<JsonObject>());
            if (doc!["next"] is null || results.Count == 0)
                break;
        }

        return items;
    }

    /// <summary>
    /// Anahtarı tek istekle dener; geçersizse BzzoiroException.
    /// </summary>
    /// <param name="key">Denenecek anahtar.</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>İstek tamamlanınca biter.</returns>
    public async Task TestAsync(string key, CancellationToken cancellationToken) =>
        _ = await SendAsync("leagues/?limit=1", key.Trim(), cancellationToken);

    private async Task<string?> CachedAsync(string path)
    {
        if (_memory.TryGetValue(path, out var entry) && entry.Until > clock.GetUtcNow())
            return entry.Body;

        return await cache.GetAsync<string>(CacheKeys.Bzzoiro(path));
    }

    private async Task StoreAsync(string path, string body, TimeSpan ttl)
    {
        if (ttl >= SharedCacheFrom)
        {
            await cache.SetAsync(CacheKeys.Bzzoiro(path), body, ttl);

            return;
        }

        var now = clock.GetUtcNow();
        if (_memory.Count >= MaxMemoryEntries)
            foreach (var old in _memory.Where(x => x.Value.Until <= now).Select(x => x.Key).ToList())
                _memory.TryRemove(old, out _);

        _memory[path] = (now + ttl, body);
    }

    private async Task<string?> SendAsync(string path, string key, CancellationToken cancellationToken)
    {
        if (key.Length == 0)
            throw new BzzoiroException("Bzzoiro API key is missing.", HttpStatusCode.Unauthorized);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(options.Value.Bzzoiro.BaseUrl), path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Token", key);
        HttpResponseMessage response;
        try
        {
            response = await clients.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new BzzoiroException($"Bzzoiro could not be reached: {ex.Message}");
        }

        using (response)
        {
            ReadQuota(response);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            if (!response.IsSuccessStatusCode)
                throw new BzzoiroException($"Bzzoiro returned HTTP {(int)response.StatusCode} for {path.Split('?')[0]}.", response.StatusCode);

            return await response.Content.ReadAsStringAsync(cancellationToken);
        }
    }

    // RateLimit-Policy: "football";q=7500;w=86400   RateLimit: "football";r=7213;t=52800
    private void ReadQuota(HttpResponseMessage response)
    {
        int? Read(string header, Regex pattern) =>
            response.Headers.TryGetValues(header, out var values) && pattern.Match(string.Join(',', values)) is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;

        if (Read("RateLimit", RemainingPattern()) is { } remaining)
            _quota = new Quota(Read("RateLimit-Policy", LimitPattern()) ?? 0, remaining, clock.GetUtcNow());
    }

    [GeneratedRegex(@";\s*r=(\d{1,9})")]
    private static partial Regex RemainingPattern();

    [GeneratedRegex(@";\s*q=(\d{1,9})")]
    private static partial Regex LimitPattern();
}

using MatchForecast.Data.Configuration;
using MatchForecast.Infrastructure.Redis;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Services.Matches;

/// <summary>
/// Elle girilen maç bilgisi düzeltmelerini (match_overrides) okur; tablo küçük olduğu için tamamı tek önbellek kaydında tutulur.
/// </summary>
/// <remarks>
/// Okuyanlar: ForecastService (tahmin yanıtındaki yayıncı) ve MatchesController.GetFeatured (ana sayfa kartları).
/// Panelden kayıt / silme sonrası InvalidateAsync çağrılır; değişiklik yeniden başlatma olmadan, bir sonraki istekte görünür.
/// Singleton'dır; veritabanını kendi kapsamında okur, böylece paralel çalışan isteklerin DbContext'ine dokunmaz.
/// Okuma başarısız olursa (DB / Redis) boş liste döner: araştırmanın bulduğu yayıncı gösterilir (fail-open).
/// </remarks>
public sealed class MatchOverrideStore(IServiceScopeFactory scopes, IRedisCacheService cache, ILogger<MatchOverrideStore> logger)
{
    // Panelden yapılan değişiklik kaydı hemen siler; süre yalnızca başka örnekte (ör. elle SQL) yapılan değişiklik içindir.
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Fikstür numarasına göre elle girilen yayıncı kanalları.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, string>> GetBroadcastsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (await cache.GetAsync<Dictionary<int, string>>(CacheKeys.MatchOverrides) is { } cached)
                return cached;

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var map = await db.MatchOverrides.AsNoTracking()
                .Where(x => x.Broadcast != null && x.Broadcast != "")
                .ToDictionaryAsync(x => x.FixtureId, x => x.Broadcast!, cancellationToken);
            await cache.SetAsync(CacheKeys.MatchOverrides, map, CacheTtl);

            return map;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Match overrides could not be read; detected values are used.");

            return new Dictionary<int, string>();
        }
    }

    /// <summary>
    /// Panelden kayıt / silme sonrası önbelleği temizler.
    /// </summary>
    public Task InvalidateAsync() => cache.RemoveAsync(CacheKeys.MatchOverrides);
}
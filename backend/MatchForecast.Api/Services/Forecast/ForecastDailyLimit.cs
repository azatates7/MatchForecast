using MatchForecast.Common.Extensions;
using System.Globalization;
using System.Security.Claims;
using MatchForecast.Api.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Api.Services.Security;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Data.Seed;
using MatchForecast.Common.Enums;
using MatchForecast.Data.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Günlük maç analizi sınırı (Forecast:DailyMatchLimit, varsayılan 5).
 * - Sayılan şey farklı maçlardır, istek sayısı değil: aynı gün daha önce açılan bir maç tekrar açılabilir, hak düşmez.
 *   Hangi açılışın sayılacağına MatchesController karar verir (CountsTowardsDailyLimitAsync): tahmini önbellekte olan açık
 *   maç (başlamamış, devre arası, 60. dakikaya gelmemiş) sayılmaz; önbellekte yoksa sayılır; kapalı maç (bitmiş,
 *   ertelenmiş, durdurulmuş, 60. dakikayı geçmiş) sayılmaz. İleride premium üyelikte sınır rol bazında artırılabilir.
 * - Hak yalnızca analiz başarıyla dönünce düşer (Record); AI hatası veya bulunamayan maç kullanıcının hakkını yemez.
 *   Kontrol ile kayıt ayrı adımlar olduğu için aynı anda gönderilen istekler sınırı en fazla birkaç maç aşabilir; kullanıcı
 *   bazında önemsiz olduğundan atomik bir script yerine bu basit yol seçildi.
 * - Gün İstanbul saatine göredir; anahtar tarihi içerdiği için gece yarısı kendiliğinden sıfırlanır (eski anahtar 2 günde silinir).
 * - Muaf: Admin (her yetkiye örtük sahip), forecast.unlimited yetkisi olan roller ve misafir. Misafir zaten yalnızca bugünün
 *   Süper Lig maçlarını açabilir ve hesabı paylaşımlı olduğu için kullanıcı bazlı sayaç anlamsızdır.
 * - Popüler (gece analiziyle hazırlanmış) maçlar önbellekte olduğu sürece sayılmaz.
 * - Redis'e ulaşılamazsa sayaç veritabanındaki işlem kaydından (forecast_requests: kullanıcının bugün ürettiği ya da
 *   görüntülediği farklı maçlar) okunur; sınır kesintide de uygulanır. Kesinti sırasında açılan maçlar da oraya yazıldığı
 *   için sayılır (Kafka açıksa kayıt birkaç saniye gecikebilir). Veritabanına da ulaşılamazsa yeni maç açılmaz (AI maliyeti
 *   korunur); bugün açılmış maçlar da bu durumda doğrulanamadığı için açılmaz.
 */
public sealed class ForecastDailyLimit(
    IRedisCacheService cache,
    IServiceScopeFactory scopes,
    IOptions<ForecastOptions> options,
    ILogger<ForecastDailyLimit> logger,
    TimeProvider clock)
{
    private static readonly TimeSpan KeyTtl = TimeSpan.FromDays(2);

    public int Limit => options.Value.DailyMatchLimit;

    public bool IsExempt(ClaimsPrincipal user) =>
        Limit <= 0
        || GuestAccess.IsGuest(user)
        || PermissionPolicy.HasPermission(user, PermissionKeys.ForecastUnlimited)
        || UserId(user) is null;

    // Maç açılabilir mi: muafsa, bugün zaten açılmışsa veya hak varsa true.
    public async Task<bool> CanOpenAsync(ClaimsPrincipal user, int fixtureId)
    {
        if (IsExempt(user))
            return true;

        var info = await cache.SetInfoAsync(Key(user), Member(fixtureId));
        if (info is { } i)
            return i.Contains || i.Count < Limit;

        // Redis'e ulaşılamadı: bugünün işlem kaydından say.
        var userName = user.Identity?.Name;
        if (string.IsNullOrEmpty(userName))
            return false;

        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            return await CanOpenFromLogAsync(db, userName, fixtureId, Limit, clock.GetIstanbulToday(), CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Daily limit could not be checked (Redis and database unavailable); fixture {FixtureId} blocked for {User}.",
                fixtureId, userName);

            return false;
        }
    }

    // Kullanıcının bugün (İstanbul) ürettiği ya da görüntülediği farklı maçlar; Redis kesintisinde sayaç yerine kullanılır.
    public static async Task<bool> CanOpenFromLogAsync(AppDbContext db, string userName, int fixtureId, int limit, DateOnly today, CancellationToken ct)
    {
        var since = today.ToDateTime(TimeOnly.MinValue); // entity'de İstanbul saati
        var opened = await db.ForecastRequests.AsNoTracking()
            .Where(x => x.InitiatedBy == userName && x.RequestedAt >= since
                        && (x.Kind == ForecastRequestKind.Generated || x.Kind == ForecastRequestKind.View))
            .Select(x => x.FixtureId)
            .Distinct()
            .ToListAsync(ct);

        return opened.Contains(fixtureId) || opened.Count < limit;
    }

    // Başarılı analizden sonra çağrılır; maç bugünün listesine eklenir (zaten varsa değişiklik olmaz).
    public Task RecordAsync(ClaimsPrincipal user, int fixtureId) =>
        IsExempt(user) ? Task.CompletedTask : cache.SetAddAsync(Key(user), Member(fixtureId), KeyTtl);

    public static string KeyFor(string userId, DateOnly day) =>
        $"forecast:daily:{userId}:{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

    private string Key(ClaimsPrincipal user) => KeyFor(UserId(user)!, clock.GetIstanbulToday());

    private static string Member(int fixtureId) => fixtureId.ToString(CultureInfo.InvariantCulture);

    private static string? UserId(ClaimsPrincipal user) => user.FindFirst("sub")?.Value;
}
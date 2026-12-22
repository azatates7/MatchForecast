using System.Globalization;
using System.Threading.RateLimiting;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Common;
using Microsoft.AspNetCore.RateLimiting;

namespace MatchForecast.Api.Services.RateLimiting;

/*
 * Rate limiting (ASP.NET Core'un yerleşik middleware'i, ek paket gerekmez). Policy'ler endpoint'lere
 * [EnableRateLimiting] ile bağlanır; attribute'u olmayan endpoint'ler etkilenmez. Ayrıntılar RateLimitOptions'ta.
 * Sayaçlar Redis'te (RedisFixedWindowRateLimiter, sabit pencere): API birden fazla örnekle çalışsa da limit ortak sayılır. Redis'e ulaşılamazsa o sırada örnek başına bellek içi sayaca düşülür (istekler engellenmez).
 * Limit aşılınca beklemeden 429 (kuyruk yok).
 */
public static class RateLimitingRegistration
{
    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var rateLimit = configuration.GetSection(RateLimitOptions.Section).Get<RateLimitOptions>() ?? new RateLimitOptions();
        // IOptions<RateLimitOptions> olarak da kayıtlı: GuestAccess.CountryCode, CF-IPCountry'ye güvenip güvenmeyeceğini buradan okur. Kayıt olmazsa IOptions varsayılan değerleri (TrustCloudflareHeader = false) döner ve ülke hiç dikkate alınmaz.
        services.Configure<RateLimitOptions>(configuration.GetSection(RateLimitOptions.Section));

        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            o.AddPolicy(RateLimitOptions.TokenPolicy, http => RedisWindow(http, RateLimitOptions.TokenPolicy,
                ClientIp(http, rateLimit), rateLimit.TokenPermitLimit, TimeSpan.FromSeconds(rateLimit.TokenWindowSeconds)));

            // Giriş yapmış kullanıcı başına; token'sız istek zaten 401 alır (limiter yetkilendirmeden sonra çalışır).
            o.AddPolicy(RateLimitOptions.AiPolicy, http => RedisWindow(http, RateLimitOptions.AiPolicy,
                UserOrIp(http, rateLimit), rateLimit.AiPermitLimit, TimeSpan.FromMinutes(rateLimit.AiWindowMinutes)));

            o.AddPolicy(RateLimitOptions.AskPolicy, http => RedisWindow(http, RateLimitOptions.AskPolicy,
                UserOrIp(http, rateLimit), rateLimit.AskPermitLimit, TimeSpan.FromMinutes(rateLimit.AskWindowMinutes)));

            // Tek (global) sayaç: pencere (60 dk) ilk temizlemeyle başlar, dolunca hak yenilenir.
            o.AddPolicy(RateLimitOptions.CacheClearPolicy, http => RedisWindow(http, RateLimitOptions.CacheClearPolicy,
                "global", rateLimit.CacheClearPermitLimit, TimeSpan.FromMinutes(rateLimit.CacheClearWindowMinutes)));

            // Frontend (api.ts) hata mesajını ProblemDetails "detail" alanından okuduğu için 429 da aynı formatta döner.
            o.OnRejected = (ctx, cancellationToken) =>
            {
                var http = ctx.HttpContext;
                var policy = http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;

                string detail;
                if (policy == RateLimitOptions.CacheClearPolicy)
                {
                    // Saat cinsinden bekleme mesajda verilmez; pencere uzun olduğu için genel mesaj gösterilir.
                    detail = Lang.T(
                        $"Cache temizleme {rateLimit.CacheClearWindowMinutes} dakika içinde en fazla {rateLimit.CacheClearPermitLimit} kez yapılabilir. Daha sonra tekrar deneyin.",
                        $"The cache can be cleared at most {rateLimit.CacheClearPermitLimit} times in {rateLimit.CacheClearWindowMinutes} minutes. Please try again later.");
                }
                else if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    var seconds = (int)Math.Ceiling(retryAfter.TotalSeconds);
                    http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                    detail = Lang.T($"Çok fazla istek gönderildi. {seconds} saniye sonra tekrar deneyin.", $"Too many requests. Please try again in {seconds} seconds.",
                        $"Zu viele Anfragen. Versuche es in {seconds} Sekunden erneut.");
                }
                else
                {
                    detail = Lang.T("Çok fazla istek gönderildi. Biraz sonra tekrar deneyin.", "Too many requests. Please try again a little later.",
                        "Zu viele Anfragen. Versuche es etwas später erneut.");
                }

                return new ValueTask(Results.Problem(detail: detail, statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(http));
            };
        });

        return services;
    }

    /*
     * İstemci IP'si. Cloudflare -> cloudflared -> nginx -> API zincirinde bağlantı adresi (ve X-Forwarded-For'un son değeri) cloudflared container'ıdır; herkes aynı IP'yi paylaşır ve limit tüm site için ortak olurdu. Cloudflare gerçek IP'yi CF-Connecting-IP ile gönderir; nginx bu header'ı olduğu gibi iletir.
     */
    private static string ClientIp(HttpContext http, RateLimitOptions rateLimit) =>
        rateLimit.TrustCloudflareHeader
        && http.Request.Headers.TryGetValue("CF-Connecting-IP", out var cfIp)
        && !string.IsNullOrWhiteSpace(cfIp)
            ? cfIp.ToString()
            : http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    // Misafirlerin hepsi aynı hesabı (aynı sub) kullanır; tek sayacı paylaşmasınlar diye misafir IP'ye göre sayılır.
    private static string UserOrIp(HttpContext http, RateLimitOptions rateLimit) =>
        http.User.FindFirst("sub")?.Value is { } userId && !GuestAccess.IsGuest(http.User) ? $"user:{userId}" : $"ip:{ClientIp(http, rateLimit)}";

    private static RateLimitPartition<string> RedisWindow(HttpContext http, string policy, string partition, int permitLimit, TimeSpan window) =>
        RateLimitPartition.Get($"{policy}:{partition}", key => new RedisFixedWindowRateLimiter(
            http.RequestServices.GetRequiredService<IRedisCacheService>(), key, permitLimit, window));
}
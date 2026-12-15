using System.Globalization;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Email;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Options;

using MatchForecast.Infrastructure.Observability;
namespace MatchForecast.Infrastructure.ApiFootball;

/*
 * API-Football günlük istek kotası takibi.
 *
 * API-Football her cevapta günlük kotayı başlıkta bildirir: x-ratelimit-requests-limit (günlük hak) ve x-ratelimit-requests-remaining (kalan). Ayrı bir istek yapılmaz; ApiFootballQuotaHandler, fikstür ve sonuç isteklerinin (iki HttpClient) cevaplarından bu değerleri okuyup buraya verir.
 *
 * - Son değer Redis'te tutulur (birden fazla API instance'ı aynı bilgiyi görür); AI kullanım ekranında gösterilir.
 * - Kalan istek OddsProvider:QuotaWarnPercent yüzdesine inince yöneticiye günde bir kez uyarı maili, kota bitince bir mail daha gider. "Günde bir kez" Redis kilidiyle sağlanır (TryLockAsync, UTC gününe göre anahtar).
 * - Mail gönderimi isteği bekletmez (arka planda); hata olursa yalnızca loglanır.
 */
public sealed class ApiFootballQuotaTracker(
    IRedisCacheService cache,
    IEmailSender emailSender,
    IOptions<OddsProviderOptions> options,
    IOptions<SmtpOptions> smtpOptions,
    IHostEnvironment environment,
    ILogger<ApiFootballQuotaTracker> logger)
{
    public const string LimitHeader = "x-ratelimit-requests-limit";
    public const string RemainingHeader = "x-ratelimit-requests-remaining";
    private const string Key = CacheKeys.ApiFootballQuota;

    public Task<ApiFootballQuotaResponse?> GetAsync() => cache.GetAsync<ApiFootballQuotaResponse>(Key);

    public async Task RecordAsync(int limit, int remaining, DateTimeOffset now)
    {
        if (limit <= 0 || remaining < 0)
            return;

        ApiFootballMetrics.Record(limit, remaining);
        await cache.SetAsync(Key, new ApiFootballQuotaResponse(limit, remaining, now), TimeSpan.FromDays(2));

        var level = WarningLevel(limit, remaining, options.Value.QuotaWarnPercent);
        if (level is null)
            return;

        var smtp = smtpOptions.Value;
        if (!smtp.Enabled || smtp.AdminEmails.Length == 0)
            return;

        // Aynı seviye için günde bir mail (kota UTC günüyle yenilendiği için anahtar UTC tarihli).
        var lockKey = CacheKeys.ApiFootballQuotaWarned(now, level);
        if (!await cache.TryLockAsync(lockKey, TimeSpan.FromHours(26)))
            return;

        _ = Task.Run(() => SendAsync(level, limit, remaining, now));
    }

    // "empty": kota bitti; "low": kalan istek eşik yüzdesinde veya altında; null: uyarı gerekmez.
    public static string? WarningLevel(int limit, int remaining, int warnPercent)
    {
        if (warnPercent <= 0 || limit <= 0)
            return null;

        if (remaining <= 0)
            return "empty";

        return remaining * 100 <= limit * warnPercent ? "low" : null;
    }

    // Başlık değerini okur; yoksa veya sayı değilse null.
    public static int? ReadHeader(HttpResponseMessage res, string name) =>
        res.Headers.TryGetValues(name, out var values)
        && int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;

    private async Task SendAsync(string level, int limit, int remaining, DateTimeOffset now)
    {
        try
        {
            var env = environment.EnvironmentName;
            var subject = level == "empty"
                ? $"[MatchForecast][{env}] API-Football günlük kotası doldu ({limit}/{limit})"
                : $"[MatchForecast][{env}] API-Football günlük kotası azaldı: {remaining}/{limit} kaldı";
            var body = $"""
                API-Football günlük istek kotası
                Zaman   : {now:yyyy-MM-dd HH:mm:ss zzz}
                Kalan   : {remaining} / {limit}

                {(level == "empty"
                    ? "Kota doldu: maç listesi ve sonuç toplama, kota yenilenene kadar API-Football'dan veri alamaz (önbellekteki listeler gösterilmeye devam eder)."
                    : "Kalan istek azaldı. Kota dolarsa maç listesi ve sonuç toplama, kota yenilenene kadar API-Football'dan veri alamaz.")}
                Güncel durum yönetim panelindeki AI kullanım sekmesinde görülebilir. Bu uyarı aynı gün tekrar gönderilmez.
                """;
            await emailSender.SendAsync(smtpOptions.Value.AdminEmails, subject, body, isHtml: false, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "API-Football quota warning e-mail could not be sent.");
        }
    }
}

/*
 * API-Football HttpClient'larının cevaplarından kota başlıklarını okur ve isteği kaydeder (ApiFootballRequestLog: uç nokta, durum, süre, kalan kota, "errors" alanı). Kayıt için gövde belleğe alınır (provider zaten tamamını okur). Okuma ya da kayıt hatası isteği hiçbir zaman bozmaz.
 */
public sealed class ApiFootballQuotaHandler(ApiFootballQuotaTracker tracker, ApiFootballRequestLog requestLog, ILogger<ApiFootballQuotaHandler> logger)
    : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        HttpResponseMessage res;
        try
        {
            res = await base.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Bağlantı hatası / zaman aşımı da kayda girer (durum 0).
            requestLog.Record(request.RequestUri, 0, ex.Message, Elapsed(started), null, DateTime.Now);
            throw;
        }

        int? remaining = null;
        try
        {
            var limit = ApiFootballQuotaTracker.ReadHeader(res, ApiFootballQuotaTracker.LimitHeader);
            remaining = ApiFootballQuotaTracker.ReadHeader(res, ApiFootballQuotaTracker.RemainingHeader);
            if (limit is not null && remaining is not null)
                await tracker.RecordAsync(limit.Value, remaining.Value, DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "API-Football quota headers could not be recorded.");
        }

        try
        {
            string? error = null;
            if (res.IsSuccessStatusCode)
            {
                await res.Content.LoadIntoBufferAsync(cancellationToken);
                error = ApiFootballRequestLog.ErrorsOf(await res.Content.ReadAsByteArrayAsync(cancellationToken));
            }
            else
                error = $"HTTP {(int)res.StatusCode}";

            requestLog.Record(request.RequestUri, (int)res.StatusCode, error, Elapsed(started), remaining, DateTime.Now);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "API-Football request could not be logged.");
        }

        return res;
    }

    private static int Elapsed(long started) =>
        (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
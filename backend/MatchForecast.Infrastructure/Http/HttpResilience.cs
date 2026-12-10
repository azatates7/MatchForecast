using System.Net;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace MatchForecast.Infrastructure.Http;

/// <summary>
/// Dış servislere giden HttpClient'lar için ortak dayanıklılık (retry, devre kesici, zaman aşımı) ayarları.
/// </summary>
/// <remarks>
/// Microsoft.Extensions.Http.Resilience (Polly v8) standart hattının üzerine kurulur; zaman aşımını HttpClient.Timeout değil bu hat yönetir.
/// HttpClient.Timeout yalnızca hattın toplam süresinin biraz üstünde bir emniyet sınırı olarak kalır.
/// Zaman aşımı TimeoutRejectedException, açık devre BrokenCircuitException fırlatır; ikisi de OperationCanceledException değildir, fail-open catch blokları bunları yakalar.
/// Kota tutan istemcilerde (API-Football) hat, kota handler'ından ÖNCE eklenmelidir; böylece her deneme ayrı ayrı kayda girer.
/// </remarks>
public static class HttpResilience
{
    // Denemeler arası bekleme: 1 sn'den başlayıp üstel artar (jitter'lı), en fazla bu kadar.
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(5);

    // Düşük trafikte devre kesicinin hiç açılmaması (varsayılan en az 100 istek) yerine birkaç istekte karar verilir.
    private const int BreakerMinimumThroughput = 5;
    private const double BreakerFailureRatio = 0.5;

    /// <summary>
    /// Veri okuyan dış API'ler (API-Football, Open-Meteo, Wikidata) için retry, devre kesici ve deneme başına zaman aşımı ekler.
    /// </summary>
    /// <remarks>
    /// Retry yalnızca güvenli metodlarda (GET, HEAD, ...) yapılır; POST / PUT tekrarlanmaz.
    /// 408, 429, 5xx, deneme zaman aşımı ve bağlantı hataları yeniden denenir.
    /// Retry-After başlığı beklenmez; dakikalarca beklemek toplam süreyi aşacağından tekrar kısa aralıkla yapılır.
    /// </remarks>
    /// <param name="builder">HttpClient kaydı.</param>
    /// <param name="attemptTimeout">Tek denemenin en uzun süresi.</param>
    /// <param name="maxRetries">İlk denemeden sonraki en fazla tekrar sayısı.</param>
    /// <returns>Zincirleme için aynı kayıt.</returns>
    public static IHttpClientBuilder AddExternalApiResilience(this IHttpClientBuilder builder, TimeSpan attemptTimeout, int maxRetries = 2)
    {
        var total = attemptTimeout * (maxRetries + 1) + MaxRetryDelay * maxRetries;

        builder.AddStandardResilienceHandler(o =>
        {
            o.AttemptTimeout.Timeout = attemptTimeout;
            o.TotalRequestTimeout.Timeout = total;

            o.Retry.MaxRetryAttempts = maxRetries;
            o.Retry.Delay = TimeSpan.FromSeconds(1);
            o.Retry.MaxDelay = MaxRetryDelay;
            o.Retry.ShouldRetryAfterHeader = false;
            o.Retry.DisableForUnsafeHttpMethods();

            ConfigureBreaker(o, attemptTimeout);
        });
        return builder.ConfigureHttpClient(c => c.Timeout = total + TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// AI sağlayıcılarına (Gemini, Claude, Groq) giden POST çağrıları için tek tekrarlı, süre bütçeli dayanıklılık ekler.
    /// </summary>
    /// <remarks>
    /// Yalnızca 500, 502, 503, 504 ve bağlantı hataları bir kez yeniden denenir; bu yanıtlarda istek işlenmediği için ücret ve kota harcanmaz.
    /// 429 (kota / dakikalık sınır) yeniden denenmez; tekrar kotayı daha da zorlar.
    /// Toplam süre eskisi gibi tek bir bütçedir: tekrar yalnızca ilk deneme hızlı hata verdiyse (ör. "model overloaded" 503) bütçe içinde yapılır.
    /// </remarks>
    /// <param name="builder">HttpClient kaydı.</param>
    /// <param name="budget">İlk deneme ve tekrar dahil toplam süre.</param>
    /// <returns>Zincirleme için aynı kayıt.</returns>
    public static IHttpClientBuilder AddAiResilience(this IHttpClientBuilder builder, TimeSpan budget)
    {
        builder.AddStandardResilienceHandler(o =>
        {
            // Polly kuralı: toplam süre deneme süresinden kısa olamaz; 1 sn fark doğrulamayı kesin geçirir, bütçeyi değiştirmez.
            o.AttemptTimeout.Timeout = budget;
            o.TotalRequestTimeout.Timeout = budget + TimeSpan.FromSeconds(1);

            o.Retry.MaxRetryAttempts = 1;
            o.Retry.Delay = TimeSpan.FromSeconds(2);
            o.Retry.ShouldRetryAfterHeader = false;
            o.Retry.ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                .Handle<HttpRequestException>()
                .HandleResult(r => r.StatusCode is HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout);

            ConfigureBreaker(o, budget);
        });
        return builder.ConfigureHttpClient(c => c.Timeout = budget + TimeSpan.FromSeconds(6));
    }

    // Polly kuralı: örnekleme süresi deneme zaman aşımının en az iki katı olmalı, yoksa hat startup'ta doğrulamadan geçmez.
    private static void ConfigureBreaker(HttpStandardResilienceOptions o, TimeSpan attemptTimeout)
    {
        var sampling = attemptTimeout * 2;
        o.CircuitBreaker.SamplingDuration = sampling > TimeSpan.FromSeconds(30) ? sampling : TimeSpan.FromSeconds(30);
        o.CircuitBreaker.MinimumThroughput = BreakerMinimumThroughput;
        o.CircuitBreaker.FailureRatio = BreakerFailureRatio;
        o.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(30);
    }
}
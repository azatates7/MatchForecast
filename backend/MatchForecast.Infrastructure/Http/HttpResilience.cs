using Microsoft.Extensions.Http.Resilience;

namespace MatchForecast.Infrastructure.Http;

/// <summary>
/// Veri okuyan dış servislere giden HttpClient'lar için ortak dayanıklılık (retry, devre kesici, zaman aşımı) ayarları.
/// </summary>
/// <remarks>
/// Microsoft.Extensions.Http.Resilience (Polly v8) standart hattının üzerine kurulur; zaman aşımını HttpClient.Timeout değil bu hat yönetir.
/// HttpClient.Timeout yalnızca hattın toplam süresinin biraz üstünde bir emniyet sınırı olarak kalır.
/// Zaman aşımı TimeoutRejectedException, açık devre BrokenCircuitException fırlatır; ikisi de OperationCanceledException değildir, fail-open catch blokları bunları yakalar.
/// Kota tutan istemcilerde (API-Football) hat, kota handler'ından ÖNCE eklenmelidir; böylece her deneme ayrı ayrı kayda girer.
/// AI istemcilerine (Gemini, Claude, Groq, eksik oyuncu araştırması) bilerek eklenmez: hata maille bildirilir, tekrar maliyet doğurur.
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
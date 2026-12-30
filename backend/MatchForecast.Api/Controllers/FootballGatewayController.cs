using System.Security.Cryptography;
using System.Text;
using MatchForecast.Infrastructure.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Controllers;

/*
 * v2 (Java) için futbol verisi: API-Football ile aynı yollar ve aynı cevap biçimi, seçili kaynaktan (FootballSourceHandler). Böylece kaynak tek yerden değişir ve numaralar iki sitede aynı kalır.
 * Yalnızca konteyner ağından kullanılır: nginx /internal yolunu iletmez. Ek olarak iki sürümün ortak API-Football anahtarı istenir.
 */
[ApiController]
[Route("internal/football")]
[AllowAnonymous]
[DisableRateLimiting]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class FootballGatewayController(IHttpClientFactory clients, IOptions<OddsProviderOptions> options) : ControllerBase
{
    private const string KeyHeader = "x-apisports-key";

    [HttpGet("{**path}")]
    public async Task<IActionResult> Get(string path, CancellationToken cancellationToken)
    {
        var expected = options.Value.ApiKey;
        if (expected.Length == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(Request.Headers[KeyHeader].ToString())))
            return NotFound();

        // Adres her zaman API-Football tabanına göre kurulur; yol başka bir sunucuyu gösteremez.
        if (path.Contains(':') || path.Contains("..") || path.StartsWith('/') || path.Contains('\\'))
            return NotFound();

        using var response = await clients.CreateClient(Infrastructure.DependencyInjection.GatewayHttpClientName).GetAsync(path + Request.QueryString, cancellationToken);

        return new ContentResult
        {
            StatusCode = (int)response.StatusCode,
            ContentType = "application/json",
            Content = await response.Content.ReadAsStringAsync(cancellationToken)
        };
    }
}

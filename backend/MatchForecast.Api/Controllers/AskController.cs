using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Ask;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace MatchForecast.Api.Controllers;

// "Yapay Zekaya Sor" sohbeti (AskService).
[ApiController]
[Route("api/ask")]
public sealed class AskController(AskService ask) : ControllerBase
{
    /// <summary>
    /// Soruyu kayıtlı maç analizleriyle cevaplar; yeni tahmin üretmez.
    /// </summary>
    /// <param name="request">Soru ve varsa ekranda açık maç.</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Cevap ve dayandığı maçlar.</returns>
    [HttpPost]
    [EnableRateLimiting(RateLimitOptions.AskPolicy)]
    public async Task<ActionResult<AskResponse>> Post([FromBody] AskRequest request, CancellationToken cancellationToken) =>
        Ok(await ask.AskAsync(request, User, GuestAccess.LeagueFor(HttpContext), cancellationToken));
}

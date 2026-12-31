using MatchForecast.Api.Services.Security;
using MatchForecast.Api.Services.Settings;
using MatchForecast.Data.Seed;
using MatchForecast.Infrastructure.FootballSource;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;

namespace MatchForecast.Api.Controllers;

/*
 * Futbol veri kaynağı seçimi (yönetim paneli => Veri kaynağı). Diğer uygulama ayarlarıyla aynı yetki; değişiklik hemen geçerli olur.
 */
[ApiController]
[Route("api/football-source")]
[RequirePermission(PermissionKeys.AppSettingsManage)]
public sealed class FootballSourceController(FootballSourceSwitcher switcher, GapMatchUpdater gaps) : ControllerBase
{
    /// <summary>
    /// Seçili kaynaklar ve Bzzoiro durumu.
    /// </summary>
    [HttpGet]
    public Task<FootballSourceResponse> Get(CancellationToken cancellationToken) => switcher.GetAsync(cancellationToken);

    /// <summary>
    /// Kaynağı değiştirir. Bzzoiro seçiliyse anahtar önce denenir; kabul edilmezse hiçbir şey değişmez.
    /// </summary>
    [HttpPut]
    public Task<FootballSourceResponse> Update(UpdateFootballSourceRequest request, CancellationToken cancellationToken) =>
        switcher.SwitchAsync(request, User.Identity?.Name, cancellationToken);

    /// <summary>
    /// Bzzoiro'da olmayan seçili takım maçlarının kayıtlı durumu; istek yapmaz.
    /// </summary>
    [HttpGet("gap")]
    public Task<FootballGapResponse> GetGap() => gaps.StatusAsync();

    /// <summary>
    /// Bu maçları gece saatini beklemeden API-Football'da arar (gün başına en çok bir istek).
    /// </summary>
    [HttpPost("gap")]
    public Task<FootballGapResponse> CheckGap(CancellationToken cancellationToken) => gaps.CheckNowAsync(cancellationToken);
}

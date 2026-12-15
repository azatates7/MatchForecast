using MatchForecast.Api.Services.Accuracy;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;

namespace MatchForecast.Api.Controllers;

/*
 * Tahmin isabet raporu: dönemde başlamış maçların tahminleri, toplanan sonuçlarla (match_results) karşılaştırılır.
 * Yalnızca accuracy.view yetkisi (Admin örtük olarak sahip) ile açılır. Hesap bellekte yapılır (AccuracyReportBuilder); satır sayısı küçüktür (günde en fazla birkaç yüz tahmin, en fazla 180 gün).
 */
[ApiController]
[Route("api/accuracy")]
[RequirePermission(PermissionKeys.AccuracyView)]
public sealed class AccuracyController(AppDbContext db, TimeProvider clock) : ControllerBase
{
    private const int MaxDays = 180;

    /// <summary>
    /// Son {days} günde (bugün dahil, başlama saatine göre) başlamış maçların isabet raporu. days 1–180, varsayılan 30.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<AccuracyReportResponse>> Get([FromQuery] int days = 30, CancellationToken cancellationToken = default) =>
        await AccuracyReportBuilder.LoadAsync(db, Math.Clamp(days, 1, MaxDays), clock.GetLocalNow().DateTime, cancellationToken);
}
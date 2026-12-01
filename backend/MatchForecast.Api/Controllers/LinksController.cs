using Hangfire;
using MatchForecast.Api.Services.Links;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Seed;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Controllers;

/*
 * Dış bağlantılar.
 * - GET api/links/transfermarkt/{kind}/{id}?name=&lang=: oyuncu (player) veya kulüp (team) için API-Football numarasıyla
 *   Transfermarkt profiline yönlendirir (302). Eşleşme yoksa Transfermarkt aramasına (name ile) yönlendirir.
 *   Tarayıcı yeni sekmede açtığı için token gönderemez: anonimdir. Yalnızca transfermarkt alan adına yönlendirir (açık yönlendirme yok), tek indeksli okuma yapar.
 * - GET/POST api/admin/links/transfermarkt: eşleştirme sayıları ve içe aktarmayı başlatma (jobs.manage).
 */
[ApiController]
public sealed class LinksController(AppDbContext db, IServiceProvider services) : ControllerBase
{
    private const int MaxNameLength = 100;

    [AllowAnonymous]
    [HttpGet("api/links/transfermarkt/{kind}/{id:int}")]
    public async Task<IActionResult> Transfermarkt(string kind, int id, [FromQuery] string? name, [FromQuery] string? lang, CancellationToken ct)
    {
        if (kind is not (TransfermarktLinkKinds.Team or TransfermarktLinkKinds.Player))
            return NotFound();
        name = name?.Trim() is { Length: > 0 } n ? (n.Length > MaxNameLength ? n[..MaxNameLength] : n) : null;

        var link = await db.TransfermarktLinks.AsNoTracking()
            .Where(x => x.Kind == kind && x.ApiFootballId == id)
            .Select(x => new { x.TransfermarktId, x.Name })
            .FirstOrDefaultAsync(ct);
        return Redirect(link is not null
            ? TransfermarktLinks.ProfileUrl(kind, link.TransfermarktId, name ?? link.Name, lang)
            : TransfermarktLinks.SearchUrl(name, lang));
    }

    public sealed record TransfermarktLinkStatus(int Teams, int Players, DateTime? ImportedAt);

    [RequirePermission(PermissionKeys.JobsManage)]
    [HttpGet("api/admin/links/transfermarkt")]
    public async Task<TransfermarktLinkStatus> Status(CancellationToken ct) => new(
        await db.TransfermarktLinks.CountAsync(x => x.Kind == TransfermarktLinkKinds.Team, ct),
        await db.TransfermarktLinks.CountAsync(x => x.Kind == TransfermarktLinkKinds.Player, ct),
        await db.TransfermarktLinks.MaxAsync(x => (DateTime?)x.ImportedAt, ct));

    // İçe aktarma birkaç dakika sürebilir: Hangfire kuyruğuna alınır. Hangfire kapalıysa (DailyForecast:Enabled=false) 409.
    [RequirePermission(PermissionKeys.JobsManage)]
    [HttpPost("api/admin/links/transfermarkt/import")]
    public IActionResult Import()
    {
        if (services.GetService<IBackgroundJobClient>() is not { } jobs)
            return Conflict();
        jobs.Enqueue<TransfermarktImportJob>(j => j.RunAsync(CancellationToken.None));
        return Accepted();
    }
}
using Hangfire;
using MatchForecast.Infrastructure.Links;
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
 *   Transfermarkt profiline yönlendirir (302). Kulüpte numara eşleşmesi yoksa ada göre bulunur (TransfermarktLinks.PickTeam);
 *   o da yoksa Transfermarkt aramasına (name ile) yönlendirir.
 *   Tarayıcı yeni sekmede açtığı için token gönderemez: anonimdir. Yalnızca transfermarkt alan adına yönlendirir
 *   (açık yönlendirme yok), tek indeksli okuma yapar.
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
        // Adreste Transfermarkt'taki ad kullanılır ("Coventry" → "coventry-city"); kayıtta ad yoksa gelen ad.
        if (link is not null)
            return Redirect(TransfermarktLinks.ProfileUrl(kind, link.TransfermarktId, link.Name.Length > 0 ? link.Name : name, lang));

        if (kind == TransfermarktLinkKinds.Team && name is not null && await FindTeamByNameAsync(name, ct) is { } team)
            return Redirect(TransfermarktLinks.ProfileUrl(kind, team.TransfermarktId, team.Name, lang));

        return Redirect(TransfermarktLinks.SearchUrl(name, lang));
    }

    // Önce düz ad anahtarı, bulunamazsa Almanca yazımı ("München" → "muenchen") denenir (TransfermarktLinks.NameKeys).
    private async Task<(int TransfermarktId, string Name)?> FindTeamByNameAsync(string name, CancellationToken ct)
    {
        foreach (var key in TransfermarktLinks.NameKeys(name))
            if (await FindTeamByKeyAsync(key, ct) is { } found)
                return found;

        return null;
    }

    // Ad anahtarı eşit ya da onunla başlayan kulüpler (indeksli LIKE 'key%'); seçim PickTeam'de.
    private async Task<(int TransfermarktId, string Name)?> FindTeamByKeyAsync(string key, CancellationToken ct)
    {
        if (key.Length < 3)
            return null;

        var prefix = key + " ";
        var candidates = await db.TransfermarktLinks.AsNoTracking()
            .Where(x => x.Kind == TransfermarktLinkKinds.Team && (x.NameKey == key || x.NameKey.StartsWith(prefix)))
            .Select(x => new { x.NameKey, x.TransfermarktId, x.Name })
            .Take(200)
            .ToListAsync(ct);

        return TransfermarktLinks.PickTeam(candidates.Select(c => (c.NameKey, c.TransfermarktId)), key) is { } id
            ? (id, candidates.First(c => c.TransfermarktId == id).Name)
            : null;
    }

    public sealed record TransfermarktLinkStatus(int Teams, int Players, DateTime? ImportedAt);

    [RequirePermission(PermissionKeys.JobsManage)]
    [HttpGet("api/admin/links/transfermarkt")]
    public async Task<TransfermarktLinkStatus> Status(CancellationToken ct) => new(
        // Kulüpte ek ad satırları da olduğundan farklı Transfermarkt numarası sayılır.
        await db.TransfermarktLinks.Where(x => x.Kind == TransfermarktLinkKinds.Team).Select(x => x.TransfermarktId).Distinct().CountAsync(ct),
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
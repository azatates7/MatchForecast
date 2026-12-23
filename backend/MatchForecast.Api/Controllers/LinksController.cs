using Hangfire;
using MatchForecast.Infrastructure.Links;
using MatchForecast.Api.Services;
using MatchForecast.Api.Services.Matches;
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
 * - GET api/links/transfermarkt/{kind}/{id}?name=&lang=: oyuncu (player) veya kulüp (team) için API-Football numarasıyla Transfermarkt profiline yönlendirir (302). Kulüpte numara eşleşmesi yoksa ada göre bulunur (TransfermarktLinks.PickTeam); o da yoksa Transfermarkt aramasına (name ile) yönlendirir. Kulüpte önce elle girilmiş karşılık (Data/manual-names.json, ManualNames) denenir. Teknik direktör (coach, id 0): lig sayfalarında (CoachPages) bulunduysa profil, yoksa ada göre arama.
 *   Tarayıcı yeni sekmede açtığı için token gönderemez: anonimdir. Yalnızca transfermarkt alan adına yönlendirir (açık yönlendirme yok), tek indeksli okuma yapar.
 * - GET/POST api/admin/links/transfermarkt: eşleştirme sayıları ve içe aktarmayı başlatma (jobs.manage).
 */
[ApiController]
public sealed class LinksController(AppDbContext db, IServiceProvider services, CoachPages coaches) : ControllerBase
{
    private const int MaxNameLength = 100;

    [AllowAnonymous]
    [HttpGet("api/links/transfermarkt/{kind}/{id:int}")]
    public async Task<IActionResult> Transfermarkt(string kind, int id, [FromQuery] string? name, [FromQuery] string? lang, CancellationToken cancellationToken)
    {
        if (kind is not (TransfermarktLinkKinds.Team or TransfermarktLinkKinds.Player or TransfermarktLinkKinds.Coach))
            return NotFound();

        name = name?.Trim() is { Length: > 0 } n ? (n.Length > MaxNameLength ? n[..MaxNameLength] : n) : null;

        if (kind == TransfermarktLinkKinds.Coach)
            return Redirect(await coaches.TransfermarktIdAsync(name) is { } coachId
                ? TransfermarktLinks.ProfileUrl(kind, coachId, name, lang)
                : TransfermarktLinks.SearchUrl(name, lang));

        if (kind == TransfermarktLinkKinds.Team && ManualNames.FindTeam(id, name) is { } manual)
            return Redirect(TransfermarktLinks.ProfileUrl(kind, manual.TransfermarktId, manual.TransfermarktName, lang));

        var link = await db.TransfermarktLinks.AsNoTracking()
            .Where(x => x.Kind == kind && x.ApiFootballId == id)
            .Select(x => new { x.TransfermarktId, x.Name })
            .FirstOrDefaultAsync(cancellationToken);
        // Adreste Transfermarkt'taki ad kullanılır ("Coventry" => "coventry-city"); kayıtta ad yoksa gelen ad.
        if (link is not null)
            return Redirect(TransfermarktLinks.ProfileUrl(kind, link.TransfermarktId, link.Name.Length > 0 ? link.Name : name, lang));

        if (kind == TransfermarktLinkKinds.Team && name is not null && await FindTeamByNameAsync(name, cancellationToken) is { } team)
            return Redirect(TransfermarktLinks.ProfileUrl(kind, team.TransfermarktId, team.Name, lang));

        return Redirect(TransfermarktLinks.SearchUrl(name, lang));
    }

    // Önce düz ad anahtarı, bulunamazsa Almanca yazımı ("München" => "muenchen") denenir (TransfermarktLinks.NameKeys).
    private async Task<(int TransfermarktId, string Name)?> FindTeamByNameAsync(string name, CancellationToken cancellationToken)
    {
        foreach (var key in TransfermarktLinks.NameKeys(name))
            if (await FindTeamByKeyAsync(key, cancellationToken) is { } found)
                return found;

        return null;
    }

    /*
     * Ad anahtarı eşit ya da onunla başlayan kulüpler (indeksli LIKE 'key%'); seçim PickTeam'de.
     * Tam eşleşen önce, sonra Transfermarkt numarası küçükten büyüğe sıralanıp sınırlanır: aday 200'den fazlaysa bile PickTeam'in aradığı kulüpler (tam eşleşen, numarası en küçük) listede kalır ve sonuç her seferinde aynı olur.
     * (Sırasız Take EF Core'da RowLimitingOperationWithoutOrderByWarning uyarısı verir.)
     */
    private async Task<(int TransfermarktId, string Name)?> FindTeamByKeyAsync(string key, CancellationToken cancellationToken)
    {
        if (key.Length < 3)
            return null;

        var prefix = key + " ";
        var candidates = await db.TransfermarktLinks.AsNoTracking()
            .Where(x => x.Kind == TransfermarktLinkKinds.Team && (x.NameKey == key || x.NameKey.StartsWith(prefix)))
            .OrderByDescending(x => x.NameKey == key)
            .ThenBy(x => x.TransfermarktId)
            .Select(x => new { x.NameKey, x.TransfermarktId, x.Name })
            .Take(200)
            .ToListAsync(cancellationToken);

        return TransfermarktLinks.PickTeam(candidates.Select(c => (c.NameKey, c.TransfermarktId)), key) is { } id
            ? (id, candidates.First(c => c.TransfermarktId == id).Name)
            : null;
    }

    public sealed record TransfermarktLinkStatus(int Teams, int Players, DateTime? ImportedAt);

    [RequirePermission(PermissionKeys.JobsManage)]
    [HttpGet("api/admin/links/transfermarkt")]
    public async Task<TransfermarktLinkStatus> Status(CancellationToken cancellationToken) => new(
        // Kulüpte ek ad satırları da olduğundan farklı Transfermarkt numarası sayılır.
        await db.TransfermarktLinks.Where(x => x.Kind == TransfermarktLinkKinds.Team).Select(x => x.TransfermarktId).Distinct().CountAsync(cancellationToken),
        await db.TransfermarktLinks.CountAsync(x => x.Kind == TransfermarktLinkKinds.Player, cancellationToken),
        await db.TransfermarktLinks.MaxAsync(x => (DateTime?)x.ImportedAt, cancellationToken));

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
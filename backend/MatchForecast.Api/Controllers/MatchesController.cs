using System.Text.Json;
using MatchForecast.Api.Observability;
using MatchForecast.Common.Extensions;
using Microsoft.EntityFrameworkCore;
using MatchForecast.Data.Configuration;
using MatchForecast.Models.Common;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Api.Services.Accuracy;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Infrastructure.Weather;
using MatchForecast.Api.Services.Security;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Api.Services.Matches;
using MatchForecast.Api.Services.Referees;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Api.Controllers;

[ApiController]
[Route("api/matches")]
public sealed class MatchesController(IOddsProvider odds, ForecastService forecastService, IRedisCacheService cache, ForecastDailyLimit dailyLimit,
    Microsoft.Extensions.Options.IOptions<ForecastOptions> forecastOptions, TimeProvider clock) : ControllerBase
{
    // Toplu uçlar en fazla bu kadar maç işler: popüler tahminlerde her maç ayrı bir AI çağrısı olabilir.
    private const int MaxPopularCount = 10;

    // Misafirin göreceği lig bağlandığı ülkeye göre değişir (GuestAccess.LeagueFor).
    private GuestLeague GuestLeague => GuestAccess.LeagueFor(HttpContext);

    /// <summary>
    /// Verilen tarihteki maçları döner. Tarih yoksa veya geçersizse bugün kullanılır. Misafir: yalnızca bugünün Süper Lig (Türkiye dışından Premier League) maçları; matches.any-date yetkisi olmayanlar: dün, bugün ve yarın.
    /// Geçmiş gün (üyede dün) analizi kayıtlı maçlardan kurulur: API-Football listesi bitmiş maçları elediği için o gün başka türlü boş görünürdü. Bitmiş maçta skor ve durum maç sonucundadır.
    /// </summary>
    /// <param name="date">Gün (YYYY-MM-DD)</param>
    /// <param name="db">Veritabanı (kayıtlı tahminler)</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Maçlar</returns>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<MatchSummary>>> GetMatches([FromQuery] string? date, [FromServices] AppDbContext db, CancellationToken cancellationToken)
    {
        if (GuestAccess.IsGuest(User))
            return Ok(GuestAccess.Filter(await odds.GetMatchesAsync(clock.GetIstanbulToday(), cancellationToken), GuestLeague));

        var day = ParseDate(date);
        var today = clock.GetIstanbulToday();
        if (!MatchDateAccess.IsAllowed(User, day, today))
            return DateNotAllowed();

        if (MatchDateAccess.OnlyAnalyzed(day, today))
            return Ok(await AnalyzedOnDayAsync(day, db, cancellationToken));

        // Bugünün listesinde dün akşam başlayıp hâlâ süren maçlar da var (gece yarısını geçen maçlar, MatchDay).
        var result = await MatchDay.WithCarryOverAsync(odds, day, cancellationToken, clock.GetIstanbulNow());

        return Ok(result);
    }

    /*
     * Geçmiş günün maç listesi: o gün başlayan ve tahmini kayıtlı (forecasts) maçlar, başlama saatine göre.
     * - Maç bilgisi kayıttaki tahminin "match" alanından okunur (üretim anındaki hali); skor ve durum maç sonucundan (match_results, ResultSettlementWorker) yazılır.
     * - Sonucu henüz yazılmamış ya da ertelenmiş ("PST") maç için fikstür (önbellekli) sorulur; alınamazsa kayıttaki hali kalır (fail-open).
     */
    private async Task<IReadOnlyList<MatchSummary>> AnalyzedOnDayAsync(DateOnly day, AppDbContext db, CancellationToken cancellationToken)
    {
        var from = day.ToDateTime(TimeOnly.MinValue);
        var to = from.AddDays(1);
        var rows = await db.Forecasts.AsNoTracking()
            .Where(f => f.Kickoff >= from && f.Kickoff < to)
            .OrderBy(f => f.Kickoff)
            .Select(f => new { f.FixtureId, f.ResultJson })
            .ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.FixtureId).ToList();
        var results = await db.MatchResults.AsNoTracking()
            .Where(r => ids.Contains(r.FixtureId))
            .ToDictionaryAsync(r => r.FixtureId, cancellationToken);

        var list = new List<MatchSummary>();
        foreach (var row in rows)
        {
            if (SavedMatch(row.ResultJson) is not { } match)
                continue;

            // Ertelenen maçın satırı ("PST") kesin değildir: maç yeni tarihte oynanıyor / oynandıysa güncel durum fikstürden alınır.
            if (results.TryGetValue(row.FixtureId, out var result) && ResultSettlementWorker.IsSettled(result))
            {
                match = match with
                {
                    Status = result.Status, Elapsed = null, ElapsedExtra = null, HomeGoals = result.HomeGoals, AwayGoals = result.AwayGoals,
                    HalftimeHome = result.HalfTimeHomeGoals, HalftimeAway = result.HalfTimeAwayGoals
                };
            }
            else
            {
                match = await CurrentMatchAsync(match, cancellationToken);
            }

            list.Add(match);
        }

        return list;
    }

    private static MatchSummary? SavedMatch(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);

            return doc.RootElement.TryGetProperty("match", out var match) ? match.Deserialize<MatchSummary>(JsonSerializerOptions.Web) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<MatchSummary> CurrentMatchAsync(MatchSummary saved, CancellationToken cancellationToken)
    {
        try
        {
            return await odds.GetMatchAsync(saved.Id, cancellationToken) ?? saved;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return saved;
        }
    }

    /*
     * Tahmini önbellekte hazır olan (anında açılan) maçların ID'leri; liste bunları işaretler. Maç listesi önbellekten okunur, her maç için yalnızca Redis'te anahtar varlığına bakılır: AI veya ek API-Football isteği yapılmaz.
     */
    [HttpGet("analyzed")]
    public async Task<ActionResult<IReadOnlyList<int>>> GetAnalyzed([FromQuery] string? date, [FromServices] AppDbContext db, CancellationToken cancellationToken)
    {
        IReadOnlyList<MatchSummary> matches;
        if (GuestAccess.IsGuest(User))
            matches = GuestAccess.Filter(await odds.GetMatchesAsync(clock.GetIstanbulToday(), cancellationToken), GuestLeague);
        else
        {
            var day = ParseDate(date);
            if (!MatchDateAccess.IsAllowed(User, day, clock.GetIstanbulToday()))
                return DateNotAllowed();

            // Geçmiş günün listesi zaten yalnızca analizi kayıtlı maçlardır: hepsi işaretlenir (önbellek 24 saatte silinmiş olabilir).
            if (MatchDateAccess.OnlyAnalyzed(day, clock.GetIstanbulToday()))
                return Ok((await AnalyzedOnDayAsync(day, db, cancellationToken)).Select(m => m.Id).ToList());

            matches = await MatchDay.WithCarryOverAsync(odds, day, cancellationToken, clock.GetIstanbulNow());
        }

        var checks = await Task.WhenAll(matches.Select(async m => (m.Id, Exists: await cache.ExistsAsync(ForecastService.CacheKey(m.Id)))));

        return Ok(checks.Where(x => x.Exists).Select(x => x.Id).ToList());
    }

    /*
     * "Günün popüler maçları": o günün son gece analizi çalışmasının hazırladığı maçların ID'leri (job_run_details.fixture_ids).
     * Kullanıcıların açtığı, önbellekte hazır diğer maçlar burada yok (onlar "analyzed" ile ✓ olarak işaretlenir).
     * Misafir yalnızca bugünün kendi maçlarını görür.
     */
    [HttpGet("picked")]
    public async Task<ActionResult<IReadOnlyList<int>>> GetPicked([FromQuery] string? date, [FromServices] JobRunStore runs,
        [FromServices] AppDbContext db, CancellationToken cancellationToken) =>
        await PickedAsync(date, runs, db, cancellationToken) is { } picked ? Ok(picked.Ids) : DateNotAllowed();

    /*
     * Ana sayfa "Günün öne çıkan maçları": popüler maçlardan (picked) tahmini hazır olanların maç sonucu olasılıkları.
     * Önbellekten / kayıttan okunur; AI çağrılmaz, günlük analiz hakkından düşmez. Her maça büyüklük puanı verilir (FeaturedImportance: araştırmadaki küresel ilgi puanı, yoksa lig); kartlarda hangi maçların gösterileceğini (analizi açık, büyükten küçüğe, en fazla 6) frontend maç listesine göre seçer.
     * Popular: maçta PopularTeams'teki bir takım var (okunurken işaretlenir, önbelleğe yazılmaz; liste değişince hemen geçerli). Frontend bu maçları büyüklükten önce alır: 8 kartın içinde mutlaka yer alırlar (Home.ts featuredCards).
     */
    [HttpGet("featured")]
    public async Task<ActionResult<IReadOnlyList<FeaturedOutcome>>> GetFeatured([FromQuery] string? date, [FromServices] JobRunStore runs,
        [FromServices] AppDbContext db, [FromServices] MatchOverrideStore overrides, [FromServices] BroadcastPages broadcastPages,
        CancellationToken cancellationToken)
    {
        if (await PickedAsync(date, runs, db, cancellationToken) is not { } picked)
            return DateNotAllowed();

        // Popüler takımın maçları önce alınır: MaxFeatured sınırına takılmasınlar.
        var ids = picked.Ids.OrderBy(id => picked.PopularTeamFixtures.Contains(id) ? 0 : 1).ToList();

        // Önce küçük özet kayıtları (Redis, paralel); yalnızca eksikler için tam tahmin okunur (önbellek, yoksa DB; DbContext paralel kullanılamadığı için sırayla) ve özeti yazılır. Tam tahmin büyük JSON'dur: her açılışta 60 tanesini okumak ana sayfayı geciktiriyordu. Özet, tahmin yeniden kaydedilince silinir.
        var top = ids.Take(MaxFeatured).ToList();
        var cached = await Task.WhenAll(top.Select(id => cache.GetAsync<FeaturedOutcome>(CacheKeys.FeaturedOutcome(id))));
        var broadcasts = await overrides.GetBroadcastsAsync(cancellationToken);
        var pageChannels = await broadcastPages.GetAsync(cancellationToken);
        var outcomes = new List<FeaturedOutcome>();
        for (var i = 0; i < top.Count; i++)
        {
            var outcome = cached[i];
            // Tahminsiz özet: bu alan eklenmeden önce ya da v2 (Java, aynı anahtar) tarafından yazılmış; kayıttan bir kez yenilenir.
            if (outcome?.TopPick is null && await forecastService.GetStoredForecastAsync(top[i], cancellationToken) is { } stored)
            {
                outcome = FeaturedImportance.Outcome(top[i], stored);
                await cache.SetAsync(CacheKeys.FeaturedOutcome(top[i]), outcome, FeaturedCacheTtl);
            }

            if (outcome is not null)
                outcomes.Add(outcome with
                {
                    Popular = picked.PopularTeamFixtures.Contains(top[i]),
                    // Panelden elle girilen yayıncı kanalı (Maç bilgileri) önce, sonra yayıncının kendi sayfası (BroadcastPages); ad tek biçimde ("Tabii Spor"). Özete yazılmaz.
                    // Araştırmanın bulduğu kanal(lar) virgülle; numaralı kanalın yanındaki numarasız marka ("beIN SPORTS") atılır (eski kayıtlar da okunurken düzelir).
                    Broadcast = (broadcasts.GetValueOrDefault(top[i]) ?? pageChannels.GetValueOrDefault(top[i])) is { } manual
                        ? GeminiAbsenceResearcher.BroadcasterName(manual) : GeminiAbsenceResearcher.Precise(outcome.Broadcast)
                });
        }

        return Ok(outcomes);
    }

    private const int MaxFeatured = 60;
    private static readonly TimeSpan FeaturedCacheTtl = TimeSpan.FromHours(12);

    /*
     * Popüler maç ID'leri; misafir yalnızca bugünün kendi maçları. Tarih izinli değilse null.
     * Kayıtlı seçim bugünkü kurallarla süzülür (DailyForecastJob.IsEligible): PopularLeagues'ten çıkarılan lig ya da listeden silinen popüler takımın maçı, gece işi yeniden çalışmadan düşer. Günün listesinde bulunmayan maç (bitip listeden çıkmış) bilinmediği için olduğu gibi kalır. Maç listesi ve popüler takımlar alınamazsa süzülmez (fail-open).
     * Günün kontenjansız maçları (DailyForecastJob.DomesticOfDay) seçimde olmasa da eklenir.
     * Gece yarısını geçip süren dünkü maçlar dünün seçimine bakılmadan popülerlik şartıyla (DailyForecastJob.CarriedOverOfDay) listenin başına eklenir; maç bitince günün listesinden düştüğü için buradan da kendiliğinden düşer.
     * PopularTeamFixtures: seçimdeki, PopularTeams'ten bir takımın oynadığı maçlar (öne çıkan kartlarda öncelikli).
     */
    private sealed record PickedMatches(IReadOnlyList<int> Ids, IReadOnlySet<int> PopularTeamFixtures);

    private async Task<PickedMatches?> PickedAsync(string? date, JobRunStore runs, AppDbContext db, CancellationToken cancellationToken)
    {
        var guest = GuestAccess.IsGuest(User);
        var day = guest ? clock.GetIstanbulToday() : ParseDate(date);
        if (!guest && !MatchDateAccess.IsAllowed(User, day, clock.GetIstanbulToday()))
            return null;

        var ids = await runs.LatestPickedAsync(day, cancellationToken);
        IReadOnlyList<MatchSummary> matches;
        IReadOnlySet<int> popularTeams;
        try
        {
            matches = guest ? await odds.GetMatchesAsync(day, cancellationToken) : await MatchDay.WithCarryOverAsync(odds, day, cancellationToken, clock.GetIstanbulNow());
            popularTeams = (await db.PopularTeams.AsNoTracking().Select(x => x.TeamId).ToListAsync(cancellationToken)).ToHashSet();
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !guest)
        {
            return new PickedMatches(ids, new HashSet<int>()); // süzülemedi: kayıtlı seçim olduğu gibi (misafirde hata yukarı gider, önceki davranış)
        }

        var byId = matches.ToDictionary(m => m.Id);
        var eligible = ids.Where(id => byId.TryGetValue(id, out var m)
                ? DailyForecastJob.IsEligible(m, popularTeams) && (!guest || GuestAccess.IsAllowed(m, GuestLeague))
                : !guest)
            .ToList();

        // Misafirin listesinde dünkü maç yok (yalnızca bugünün maçları); üyede gece yarısını geçip süren uygun maçlar başa.
        eligible.InsertRange(0, DailyForecastJob.CarriedOverOfDay(matches, day, popularTeams)
            .Where(m => !eligible.Contains(m.Id))
            .Select(m => m.Id));

        /*
         * Kontenjansız maçlar (Süper Lig, Türkiye Kupası, popüler takımlar) seçimde olmasa da eklenir: gece işi başlamış / bitmiş maçı hedeflemez, maçın tahmini üretilemediyse de kayda girmez; o gün oynanan, devam eden ve biten bu maçlar "Günün popüler maçları"ndan düşmesin. Yalnızca o günün maçları (gece yarısını geçen dünkü maçlar zaten yukarıda).
         */
        eligible.AddRange(DailyForecastJob.DomesticOfDay(matches, day, popularTeams)
            .Where(m => (!guest || GuestAccess.IsAllowed(m, GuestLeague)) && !eligible.Contains(m.Id))
            .Select(m => m.Id));
        var popular = eligible.Where(id => byId.TryGetValue(id, out var m) && DailyForecastJob.HasPopularTeam(m, popularTeams)).ToHashSet();

        return new PickedMatches(eligible, popular);
    }

    /// <summary>
    /// Günün popüler maçlarını döner (varsayılan 10).
    /// </summary>
    [HttpGet("popular")]
    public async Task<ActionResult<IReadOnlyList<MatchSummary>>> GetPopular([FromQuery] string? date, [FromQuery] int? count, CancellationToken cancellationToken)
    {
        if (GuestAccess.IsGuest(User))
            return Ok(GuestAccess.Filter(await odds.GetPopularMatchesAsync(clock.GetIstanbulToday(), ClampCount(count), cancellationToken), GuestLeague));

        var day = ParseDate(date);
        if (!MatchDateAccess.IsAllowed(User, day, clock.GetIstanbulToday()))
            return DateNotAllowed();

        var result = await odds.GetPopularMatchesAsync(day, ClampCount(count), cancellationToken);

        return Ok(result);
    }

    /// <summary>
    /// Günün popüler maçları için toplu tahmin üretir.
    /// </summary>
    [HttpGet("popular/forecasts")]
    [EnableRateLimiting(RateLimitOptions.AiPolicy)]
    // Toplu AI çağrısı (10 maça kadar); günlük maç sınırını atlamasın diye yalnızca sınırsız kullanıcılara (Admin dahil) açık. Misafire kapalı.
    [RequirePermission(PermissionKeys.ForecastUnlimited)]
    public async Task<ActionResult<IReadOnlyList<ForecastResult>>> GetPopularForecasts(
        [FromQuery] string? date, [FromQuery] int? count, [FromQuery] bool? refresh, CancellationToken cancellationToken)
    {
        var day = ParseDate(date);
        if (!MatchDateAccess.IsAllowed(User, day, clock.GetIstanbulToday()))
            return DateNotAllowed();

        var result = await forecastService.GetPopularForecastsAsync(day, ClampCount(count), CanRefresh(refresh), cancellationToken, Initiator);

        return Ok(result.Select(ForViewer).ToList());
    }

    /*
     * Tek maçın güncel durumu (skor, dakika, İY, stat). Listede olmayan seçili maç için: bitince listeden düşen maç ya da başka günden bağlantıyla açılan maç. Ekran canlıyken dakikada bir sorar; önbellek canlıda 1 dk olduğundan maç başına dakikada en fazla bir API-Football isteği olur.
     */
    [HttpGet("{id:int}")]
    public async Task<ActionResult<MatchSummary>> GetMatch(int id, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(id, cancellationToken);
        if (match is null || (GuestAccess.IsGuest(User) && !GuestAccess.IsAllowedToday(match, GuestLeague)))
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));

        return Ok(match);
    }

    // Canlı veya bitmiş maçın olayları: gol (skor, asist), kart, oyuncu değişikliği, penaltı, VAR. Başlamamış maçta boş.
    // Ekran canlı maçta dakikada bir sorar; sağlayıcı 60 sn önbellekler (maç başına dakikada en fazla 1 API isteği).
    // Misafir yalnızca analiz edebildiği maçları görür (bugünün izinli maçları).
    [HttpGet("{id:int}/events")]
    public async Task<ActionResult<IReadOnlyList<MatchEvent>>> GetEvents(int id, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(id, cancellationToken);
        if (match is null || (GuestAccess.IsGuest(User) && !GuestAccess.IsAllowedToday(match, GuestLeague)))
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));

        return Ok(await odds.GetEventsAsync(match, cancellationToken));
    }

    /*
     * Canlı / biten maçın takım istatistikleri (topa sahip olma, şut, xG, korner, faul, kart). Canlıda da bitmiş maçta da herkese açık (misafir yalnızca bugünün izinli maçlarında). Başlamamış maçta 204. Kullanıcı sayısı API-Football kotasını artırmaz: canlıda bile istek önbellekten döner, dış API'ye dakikada en fazla bir kez gidilir.
     * Önbellek canlıda kısa, bitende uzun (ApiFootballOddsProvider.GetStatisticsAsync; ikinci yarı analiziyle aynı kayıt).
     */
    [HttpGet("{id:int}/statistics")]
    public async Task<ActionResult<MatchStatistics>> GetStatistics(int id, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(id, cancellationToken);
        if (match is null || (GuestAccess.IsGuest(User) && !GuestAccess.IsAllowedToday(match, GuestLeague)))
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));

        var stats = await odds.GetStatisticsAsync(match, cancellationToken);

        return stats is null ? NoContent() : Ok(stats);
    }

    /*
     * İki takımın maç öncesi son 5 maçı (tarih, saha, rakip, skor, sonuç). Herkese açık (misafir yalnızca bugünün izinli maçlarında; istatistiklerle aynı kural). Her maçta yolculuk türü (iç saha / otobüs / uçak) şehirler arası mesafeden (Open-Meteo geocoding, 30 gün önbellek) hesaplanır; mesafe bulunamazsa boş kalır. Veri formla aynı istekten gelir (fixtures?team=&last=20, takım başına önbellekli); ek API isteği ve AI çağrısı yoktur. Takım numarası bilinmeyen maçta 204.
     */
    [HttpGet("{id:int}/recent-form")]
    public async Task<ActionResult<MatchRecentForm>> GetRecentForm(int id, [FromServices] IWeatherProvider geo, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(id, cancellationToken);
        if (match is null || (GuestAccess.IsGuest(User) && !GuestAccess.IsAllowedToday(match, GuestLeague)))
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));

        if (match.HomeTeamId is not { } homeId || match.AwayTeamId is not { } awayId)
            return NoContent();

        var home = await odds.GetRecentMatchesAsync(homeId, cancellationToken);
        var away = await odds.GetRecentMatchesAsync(awayId, cancellationToken);
        Task<double?> Distance(string from, string to) => geo.DistanceKmAsync(from, to, cancellationToken);

        return Ok(new MatchRecentForm(
            await RecentForm.WithTravelAsync(RecentForm.Before(match.HomeTeam, home, match.Kickoff), home, match.VenueCity, Distance),
            await RecentForm.WithTravelAsync(RecentForm.Before(match.AwayTeam, away, match.Kickoff), away, null, Distance)));
    }

    /*
     * Canlı ya da bitmiş maçta oyuncu puanları (herkese açık; misafir yalnızca bugünün izinli maçlarında). Maç başlamadıysa ya da puan henüz yoksa 204. Önbellek: canlıda 3 dk, bitmişte 12 saat, puan yoksa 15 dk (ApiFootballOddsProvider.GetPlayerRatingsAsync).
     */
    [HttpGet("{id:int}/ratings")]
    public async Task<ActionResult<MatchPlayerRatings>> GetPlayerRatings(int id, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(id, cancellationToken);
        if (match is null || (GuestAccess.IsGuest(User) && !GuestAccess.IsAllowedToday(match, GuestLeague)))
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));

        var ratings = await odds.GetPlayerRatingsAsync(match, cancellationToken);

        return ratings is null ? NoContent() : Ok(ratings);
    }

    /*
     * Hakemin bu sezon bu ligde yönettiği maçların türe göre özeti (büyük maç, güçlü – orta, güçlü – zayıf, orta – zayıf ...; TeamStrength): sonuç, kart ve penaltı dağılımı (RefereeRecordBuilder). Misafir kuralı diğer maç uçlarıyla aynı. Hakem açıklanmadıysa ya da bu ligde maçı yoksa 204. AI çağrılmaz; API-Football istekleri önbellekli (sezon maçları 12 saat, maç olayları 30 gün).
     */
    [HttpGet("{id:int}/referee-record")]
    public async Task<ActionResult<RefereeRecord>> GetRefereeRecord(int id, [FromServices] ILogger<MatchesController> logger, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(id, cancellationToken);
        if (match is null || (GuestAccess.IsGuest(User) && !GuestAccess.IsAllowedToday(match, GuestLeague)))
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));

        // Puan durumu alınamazsa (kota, lig usulü değil) özet yine çıkarılır; takım gücü güçlü takım listesinden.
        LeagueStandings? standings = null;
        try
        {
            standings = await odds.GetStandingsAsync(match, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Referee record: standings unavailable for fixture {FixtureId}", id);
        }

        var record = await RefereeRecordBuilder.LoadAsync(odds, match, standings, cancellationToken, logger);

        return record is null ? NoContent() : Ok(record);
    }

    /*
     * İki takımın teknik direktörü (herkese açık, misafir yalnızca bugünün izinli maçlarında): maç başlığı tahminden bağımsız gösterir (bitmiş / analizi kapalı ya da tahmini olmayan maçlar). Maça 90 dk kala ve sonrasında resmi 11'deki ad (maça özel), yoksa API-Football'un teknik direktör kaydı (önbellek 1 gün). Bulunamazsa 204. AI çağrılmaz.
     */
    /*
     * Bitmiş maçta kayıtlı tahminin sonucu ("Tahmin nasıl sonuçlandı ?"): seçilen tahminler tek tek tuttu / tutmadı.
     * Misafir kuralı diğer maç uçlarıyla aynı. Maç bitmediyse, tahmini yoksa ya da skor henüz yoksa 204. AI çağrılmaz.
     */
    [HttpGet("{id:int}/settlement")]
    public async Task<ActionResult<MatchSettlementResponse>> GetSettlement(int id, [FromServices] AppDbContext db, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(id, cancellationToken);
        if (match is null || (GuestAccess.IsGuest(User) && !GuestAccess.IsAllowedToday(match, GuestLeague)))
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));

        if (!MatchStatus.IsFinished(match.Status))
            return NoContent();

        var settlement = await ForecastSettlement.LoadAsync(db, match, cancellationToken);

        return settlement is null ? NoContent() : Ok(settlement);
    }

    /// <summary>
    /// Bahis şirketlerinin ortalama maç öncesi oranları; şirket adı verilmez (herkese açık; misafir kuralı diğer maç uçlarıyla aynı).
    /// Oranlar piyasa karşılaştırmasıyla aynı kayıttan okunur (önbellek 1 saat), ayrı API-Football isteği harcanmaz.
    /// </summary>
    /// <param name="id">Maç numarası</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Oranlar; bu maça oran yoksa 204, maç yoksa ya da misafire kapalıysa 404</returns>
    [HttpGet("{id:int}/market-odds")]
    public async Task<ActionResult<MarketOdds>> GetMarketOdds(int id, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(id, cancellationToken);
        if (match is null || (GuestAccess.IsGuest(User) && !GuestAccess.IsAllowedToday(match, GuestLeague)))
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));

        var market = await odds.GetMarketOddsAsync(id, cancellationToken);

        return market is null ? NoContent() : Ok(market);
    }

    [HttpGet("{id:int}/coaches")]
    public async Task<ActionResult<MatchCoaches>> GetCoaches(int id, [FromServices] ILogger<MatchesController> logger, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(id, cancellationToken);
        if (match is null || (GuestAccess.IsGuest(User) && !GuestAccess.IsAllowedToday(match, GuestLeague)))
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));

        IReadOnlyList<TeamLineup>? lineups = null;
        if (match.Kickoff - clock.GetLocalNow() <= LineupCoachLead)
            try
            {
                lineups = await odds.GetLineupsAsync(id, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Lineups for the coaches of fixture {FixtureId} could not be loaded.", id);
            }

        return await forecastService.GetCoachesAsync(match, lineups, cancellationToken) is { } coaches ? Ok(coaches) : NoContent();
    }

    // Resmi 11 bu süreden önce açıklanmaz; daha önce sorulmaz (boş cevap da API isteği harcar).
    private static readonly TimeSpan LineupCoachLead = TimeSpan.FromMinutes(90);

    /*
     * Maçın liginin puan durumu (maçın grubu; herkese açık, misafir yalnızca bugünün izinli maçlarında). Lig usulü olmayan turnuvada ya da veri yoksa 204. Önbellek lig ve sezon başına 15 dk (ApiFootballOddsProvider.GetStandingsAsync).
     */
    [HttpGet("{id:int}/standings")]
    public async Task<ActionResult<LeagueStandings>> GetStandings(int id, [FromServices] ILogger<MatchesController> logger, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(id, cancellationToken);
        if (match is null || (GuestAccess.IsGuest(User) && !GuestAccess.IsAllowedToday(match, GuestLeague)))
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));

        var standings = await odds.GetStandingsAsync(match, cancellationToken);
        if (standings is null)
            return NoContent();

        // Canlı puan durumu: bugünün (ve maçın gününün) listesinden ligin oynanan maçları işlenir; liste önbellekte (canlı maç varken 1 dk). Seçili maç ayrıca kendi kaydından (canlıyken 1 dk) eklenir: listede bulunamasa ya da lig / sezon eşleşmese de kendi skoru tabloya yansır (listedeki kopya varsa o kullanılır). Alınamazsa tablo canlı skorlarsız döner (uyarı loglanır).
        try
        {
            var current = await odds.GetMatchAsync(id, cancellationToken) ?? match;
            var league = new List<MatchSummary>();
            if (current.LeagueId is { } leagueId)
                foreach (var day in new[] { clock.GetIstanbulToday(), IstanbulTime.LocalDate(current.Kickoff) }.Distinct())
                    league.AddRange((await odds.GetMatchesAsync(day, cancellationToken)).Where(m =>
                        m.LeagueId == leagueId && (m.Season is null || current.Season is null || m.Season == current.Season)));

            league.Add(current);
            standings = ApiFootballOddsProvider.ApplyLive(standings, league);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Live scores could not be applied to the standings of fixture {FixtureId}.", id);
        }

        return Ok(standings);
    }

    /// <summary>
    /// Maç için AI tahmini üretir (gol/korner/kart beklentileri ve 10 tahmin); refresh=true ise önbelleği atlar.
    /// </summary>
    [HttpGet("{id:int}/forecast")]
    [EnableRateLimiting(RateLimitOptions.AiPolicy)]
    public async Task<ActionResult<ForecastResult>> GetForecast(int id, [FromQuery] bool? refresh, CancellationToken cancellationToken)
    {
        // Misafir yalnızca bugünün izinli ligindeki (GuestAccess) maçları analiz edebilir; diğerleri yokmuş gibi 404 döner (AI çağrılmaz).
        if (GuestAccess.IsGuest(User))
        {
            var match = await odds.GetMatchAsync(id, cancellationToken);
            if (match is null || !GuestAccess.IsAllowedToday(match, GuestLeague))
                return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));
        }

        // Günlük maç sınırı (ForecastDailyLimit): bugün açılmış maçlar sınırdan bağımsız tekrar açılır.
        // Tahmini önbellekte olan açık maç ve kapalı maç (bitmiş / ertelenmiş / durdurulmuş / 60. dk geçmiş) sayılmaz.
        var counted = await CountsTowardsDailyLimitAsync(id, CanRefresh(refresh), cancellationToken);
        if (counted && !await dailyLimit.CanOpenAsync(User, id))
        {
            AppMetrics.DailyLimitHit();

            return Problem(statusCode: StatusCodes.Status429TooManyRequests, detail: Lang.T(
                $"Günlük analiz hakkın doldu ({dailyLimit.Limit}/{dailyLimit.Limit}). Bugün açtığın maçları tekrar görüntüleyebilirsin; yeni maçlar gece yarısı (TSİ) açılır.",
                $"You have used all your daily analyses ({dailyLimit.Limit}/{dailyLimit.Limit}). You can still view the matches you opened today; new matches unlock at midnight (Istanbul time)."));
        }

        // Önbellek ya da kayıtlı tahmin varsa o döner; Gemini yalnızca hiç tahmin yoksa veya "Yeniden analiz et" ile çağrılır.
        ForecastResult result;
        try
        {
            // freshInputs yalnızca refresh=true (Yeniden analiz et, forecast.refresh yetkisi) iken etkilidir: araştırma ve veri önbellekleri de atlanır.
            result = await forecastService.GetForecastAsync(id, CanRefresh(refresh), cancellationToken, Initiator, useSaved: true, freshInputs: true);
        }
        catch (OperationCanceledException) when (counted)
        {
            // İstemci ayrıldı ama tahmin üretilip önbelleğe yazıldıysa (iptal son adımlara denk geldi) hak yine düşer; yoksa sonraki açılış "önbellekte" sayılıp hak düşmeden tahmin alınabilirdi. Üretim yarıda kaldıysa (Gemini çağrısı iptal edildi) önbellek yoktur, hak düşmez. Kayıt iptalden bağımsız yazılır.
            if (await cache.ExistsAsync(ForecastService.CacheKey(id)))
                await dailyLimit.RecordAsync(User, id);

            throw;
        }
        if (counted)
            await dailyLimit.RecordAsync(User, id);

        // Resmi 11 (sonradan açıklandıysa) ve maç öncesi yenileme zamanı; Hangfire kapalıysa yenileme planlanmaz.
        result = await forecastService.WithLiveDetailsAsync(result,
            HttpContext.RequestServices.GetService<Hangfire.IRecurringJobManager>() is not null, cancellationToken);

        return Ok(ForViewer(result));
    }

    /// <summary>
    /// Maçın kayıtlı son tahminini döner (önbellek, yoksa veritabanı); analizi kapalı maçta da (bitti, 60. dk geçti, ertelendi).
    /// </summary>
    /// <remarks>
    /// Bitmiş ya da 60. dakikayı geçmiş maçta herkese açıktır (misafir yine yalnızca açabildiği maçlarda: GuestAccess).
    /// Diğer maçlarda accuracy.view yetkisi (Admin) ya da üyenin listede görebildiği gün (dün, bugün, yarın: MatchDateAccess) gerekir; yoksa 403.
    /// AI çağrılmaz, günlük hakka sayılmaz. Kayıt yoksa 204.
    /// </remarks>
    /// <param name="id">Maç numarası.</param>
    /// <param name="cancellationToken">İptal tokenı</param>
    /// <returns>Kayıtlı tahmin ya da 204</returns>
    [HttpGet("{id:int}/forecast/saved")]
    public async Task<ActionResult<ForecastResult>> GetSavedForecast(int id, CancellationToken cancellationToken)
    {
        if (!PermissionPolicy.HasPermission(User, PermissionKeys.AccuracyView))
        {
            var match = await odds.GetMatchAsync(id, cancellationToken);
            if (match is null || !CanSeeSaved(match))
                return Problem(statusCode: StatusCodes.Status403Forbidden, detail: Lang.T(
                    "Bu maçın kayıtlı analizini görme yetkin yok.", "You do not have access to this match's saved analysis."));
        }

        var saved = await forecastService.GetStoredForecastAsync(id, cancellationToken);
        if (saved is null)
            return NoContent();

        return Ok(ForViewer(saved with { Absences = SquadValues.Apply(saved.Match, saved.Absences) }));
    }

    private bool CanSeeSaved(MatchSummary match)
    {
        var open = ForecastService.IsSavedPublic(match, clock.GetLocalNow());

        return GuestAccess.IsGuest(User)
            ? open && GuestAccess.IsAllowedToday(match, GuestLeague)
            : open || MatchDateAccess.IsAllowed(User, IstanbulTime.LocalDate(match.Kickoff), clock.GetIstanbulToday());
    }

    /*
     * Günlük hakka sayılır mı:
     * - Yenileme (yeni analiz üretir) her zaman sayılır.
     * - Tahmin önbellekteyse sayılmaz (başlamamış, devre arası ya da 60. dakikaya gelmemiş maç; gece analizi önbelleği doldurur). Önbellekte yoksa her yeni maç sayılır (kayıttan gösterilse de).
     * - Kapalı maç (bitmiş, ertelenmiş, durdurulmuş, 60. dakikayı geçmiş) sayılmaz: analiz üretilmez, kapalı mesajı döner.
     * Muaf kullanıcıda (Admin, misafir, forecast.unlimited) maç sorgusu yapılmaz.
     */
    private async Task<bool> CountsTowardsDailyLimitAsync(int id, bool refresh, CancellationToken cancellationToken)
    {
        if (dailyLimit.IsExempt(User))
            return false;

        if (refresh)
            return true;

        if (await cache.ExistsAsync(ForecastService.CacheKey(id)))
            return false;

        var match = await odds.GetMatchAsync(id, cancellationToken);

        return match is not null && ForecastService.ClosedReason(match, clock.GetLocalNow()) is null;
    }

    /*
     * İkinci yarı analizi: devre arasında maç başına bir kez üretilir (yalnızca HT; sonra değişmez). Üretilmişse aynısı döner.
     * Günlük analiz sınırına sayılmaz (maç başına tek AI çağrısı, herkes aynısını görür). Erişim: Forecast:SecondHalfOpenToAll açıkken herkes; kapalıyken forecast.second-half yetkisi (ör. Pro grubu). Misafir yalnızca kendi maçlarında.
     */
    [HttpPost("{id:int}/second-half")]
    [EnableRateLimiting(RateLimitOptions.AiPolicy)]
    public async Task<ActionResult<ForecastResult>> CreateSecondHalf(int id, CancellationToken cancellationToken)
    {
        if (!CanSeeSecondHalf())
            return Problem(statusCode: StatusCodes.Status403Forbidden, detail: Lang.T(
                "İkinci yarı analizi için yetkin yok.", "You do not have access to the second-half analysis."));

        if (GuestAccess.IsGuest(User))
        {
            var match = await odds.GetMatchAsync(id, cancellationToken);
            if (match is null || !GuestAccess.IsAllowedToday(match, GuestLeague))
                return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));
        }

        var result = await forecastService.GetSecondHalfAsync(id, Initiator, cancellationToken);
        result = await forecastService.WithLiveDetailsAsync(result,
            HttpContext.RequestServices.GetService<Hangfire.IRecurringJobManager>() is not null, cancellationToken);

        return Ok(ForViewer(result));
    }

    private bool CanSeeSecondHalf() =>
        forecastOptions.Value.SecondHalfOpenToAll || PermissionPolicy.HasPermission(User, PermissionKeys.ForecastSecondHalf);

    /*
     * Önbellekteki kayıt herkes için ortaktır; kişiye göre alanlar burada çıkarılır:
     * - Piyasa karşılaştırması: misafir dışında herkese; misafirde yalnızca forecast.market yetkisi verildiyse.
     * - İkinci yarı analizi: CanSeeSecondHalf.
     */
    private ForecastResult ForViewer(ForecastResult result)
    {
        if (result.Market is not null && GuestAccess.IsGuest(User) && !PermissionPolicy.HasPermission(User, PermissionKeys.ForecastMarket))
            result = result with { Market = null };

        if (result.SecondHalf is not null && !CanSeeSecondHalf())
            result = result with { SecondHalf = null };

        return result;
    }

    private ObjectResult DateNotAllowed() => Problem(statusCode: StatusCodes.Status400BadRequest,
        detail: Lang.T("Yalnızca dünün, bugünün ve yarının maçları görüntülenebilir.", "Only yesterday's, today's and tomorrow's matches can be viewed."));

    private static int ClampCount(int? count) => Math.Clamp(count ?? MaxPopularCount, 1, MaxPopularCount);

    /*
     * Önbelleği atlayıp AI'ı yeniden çağırmak forecast.refresh yetkisi (Admin dahil) ister; diğerleri için refresh yok sayılır.
     * Frontend'in "tekrar dene" butonu (refresh=true) yalnızca hata sonrası görünür; o durumda cache'te kayıt olmadığından normal kullanıcı için de AI yeniden çağrılır, yani davranış bozulmaz.
     */
    // İşlem kaydındaki başlatan: giriş yapmış kullanıcının adı, yoksa "guest".
    private string Initiator => User.Identity?.Name is { Length: > 0 } name ? name : "guest";

    private bool CanRefresh(bool? refresh) => refresh == true && PermissionPolicy.HasPermission(User, PermissionKeys.ForecastRefresh);

    private DateOnly ParseDate(string? date) =>
        DateOnly.TryParse(date, out var d) ? d : clock.GetIstanbulToday(); // Tarih yoksa İstanbul'a göre bugün.
}
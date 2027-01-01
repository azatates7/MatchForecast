using MatchForecast.Api.Services.Matches;
using MatchForecast.Api.Observability;
using MatchForecast.Common.Enums;
using MatchForecast.Common.Extensions;
using MatchForecast.Infrastructure.Weather;
using System.Text.Json;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using MatchForecast.Api.Options;
using Microsoft.Extensions.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Api.Services.Locks;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.AI;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Persistence;
using MatchForecast.Infrastructure.Referees;
using MatchForecast.Api.Services.Referees;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Tahmin akışı:
 * 1. Maç bilgisi (API-Football, cache'li).
 * 2. Model, metriklerin beklenen değerlerini JSON olarak verir.
 * 3. ProjectionBuilder değerleri doğrular, Poisson ile aralık ve olasılıkları hesaplar.
 * 4. PredictionSelector katalogdan tahmin listesini seçer.
 * 5. Piyasa karşılaştırması (MarketBlender): maç öncesi oranlar alınır, model ile karşılaştırılır. Karşılaştırma misafir hariç herkese gösterilir (MatchesController.ForViewer); piyasa maç sonu gol beklentisine küçük ağırlıkla, ilk yarı sonucuna MarketWeight ile katılır. Oran alınamazsa tahmin yine üretilir.
 * 6. Sonuç Redis'e (okuma için) ve veritabanına (kalıcı kayıt, IForecastStore) yazılır.
 * Ek bilgiler (hepsi fail-open, alınamazsa tahmin yine üretilir): teknik direktörler (API-Football /coachs, takım başına 1 günlük önbellek) ve maça PreMatchMinutes kala açıklandıysa resmi ilk 11'ler (prompt'a da girer).
 * Okunurken WithLiveDetailsAsync resmi 11'i (sonradan açıklandıysa) ve planlanan maç öncesi yenileme zamanını ekler.
 */
public sealed class ForecastService(
    IOddsProvider odds,
    IForecastAiClient ai,
    IRedisCacheService cache,
    IForecastStore store,
    IAiUsageStore usageStore,
    IAbsenceResearcher absenceResearcher,
    IOptions<AiOptions> aiOptions,
    IOptions<AbsencesOptions> absenceOptions,
    IOptions<ForecastOptions> forecastOptions,
    ILogger<ForecastService> logger,
    IWeatherProvider? weather = null,
    IRefereePhotoProvider? refereePhotos = null,
    DistributedLock? locks = null,
    TimeProvider? clock = null,
    ForecastCalibrationStore? calibrationStore = null,
    BroadcastPages? broadcastPages = null,
    CoachPages? coachPages = null,
    RefereePages? refereePages = null,
    LineupPages? lineupPages = null,
    GoalTypePages? goalTypePages = null,
    ScoreNews? scoreNews = null)
{
    // Saat tek yerden (DI: TimeProvider.System); testlerde doğrudan oluşturulursa sistem saati.
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    // DI'da kayıtlı kilit (Redis + veritabanı yedeği); testlerde doğrudan oluşturulursa yalnızca Redis.
    private readonly DistributedLock _locks = locks ?? new DistributedLock(cache, null);

    /*
     * Aynı maç için eşzamanlı cache miss'lerde AI bir kez çağrılsın (ör. ön ısıtma çalışırken kullanıcı aynı maça tıklarsa).
     * İki katman (LockFixtureAsync):
     * - Süreç içi: sabit sayıda kilit (maç id'sine göre), maç başına nesne birikmez. Aynı süreçteki istekler Redis'e gitmeden burada sıraya girer.
     * - Süreçler arası: Redis kilidi (forecast:lock:{id}); API birden fazla örnekle çalışırsa da maç bir kez üretilir. Kilit FixtureLockTtl sonra kendiliğinden düşer (sahibi çökerse kalıcı kalmaz). Başkasındaysa FixtureLockPoll aralıkla denenir; en fazla FixtureLockTtl beklenir, sonra kilitsiz devam edilir. Redis'e ulaşılamazsa veritabanı kilidi (DistributedLock), ona da ulaşılamazsa yalnızca süreç içi kilit uygulanır (fail-open).
     */
    private static readonly SemaphoreSlim[] FixtureLocks =
        Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    // Üretim (eksik oyuncu araması + AI + API-Football) bu süreyi aşmamalı; Ollama'nın 300 sn zaman aşımı dahil.
    private static readonly TimeSpan FixtureLockTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FixtureLockPoll = TimeSpan.FromSeconds(1);

    public static string FixtureLockKey(int fixtureId) => CacheKeys.ForecastLock(fixtureId);

    private async Task<FixtureLock> LockFixtureAsync(int fixtureId, CancellationToken cancellationToken)
    {
        var gate = FixtureLocks[(fixtureId & int.MaxValue) % FixtureLocks.Length];
        await gate.WaitAsync(cancellationToken);
        try
        {
            var key = FixtureLockKey(fixtureId);
            var waitUntil = _clock.GetUtcNow() + FixtureLockTtl;
            while (true)
            {
                var lease = await _locks.AcquireAsync(key, FixtureLockTtl, failOpen: true, cancellationToken);
                if (lease.Acquired)
                    return new FixtureLock(_locks, key, lease, gate);

                if (_clock.GetUtcNow() >= waitUntil)
                {
                    logger.LogWarning("Fixture {FixtureId} lock is still held after {Wait}; continuing without the distributed lock.",
                        fixtureId, FixtureLockTtl);

                    return new FixtureLock(_locks, key, LockLease.Unlocked, gate);
                }

                await Task.Delay(FixtureLockPoll, cancellationToken);
            }
        }
        catch
        {
            gate.Release();
            throw;
        }
    }

    // Önce dağıtık kilit (yalnızca kendi kiralamasıysa), sonra süreç içi kilit bırakılır.
    private sealed class FixtureLock(DistributedLock locks, string key, LockLease lease, SemaphoreSlim gate) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await locks.ReleaseAsync(key, lease);
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString
    };

    // Yalnızca kullanıcı isteği (MatchesController) çağırır: kayıtlı tahmin varsa o döner (useSaved), AI çağrılmaz.
    public async Task<IReadOnlyList<ForecastResult>> GetPopularForecastsAsync(DateOnly date, int count, bool refresh, CancellationToken cancellationToken,
        string? initiatedBy = null)
    {
        var popularMatches = await odds.GetPopularMatchesAsync(date, count, cancellationToken);
        var results = new List<ForecastResult>();

        foreach (var match in popularMatches)
        {
            try
            {
                var forecast = await GetForecastAsync(match.Id, refresh, cancellationToken, initiatedBy, useSaved: true);
                results.Add(forecast);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not generate forecast for popular match {Id} ({Home} vs {Away})", match.Id, match.HomeTeam, match.AwayTeam);
            }
        }

        return results;
    }

    // Maç listesindeki "analiz edildi" işareti de bu anahtara bakar (MatchesController.GetAnalyzed).
    public static string CacheKey(int fixtureId) => CacheKeys.Forecast(fixtureId);

    /// <summary>
    /// Maçın tahminini döndürür; önbellekte yoksa üretir (ya da kayıtlı tahmini döndürür) ve hakem fotoğrafını ekler.
    /// </summary>
    /// <param name="fixtureId">Maç numarası.</param>
    /// <param name="refresh">true: önbellek atlanır, tahmin yeniden üretilir.</param>
    /// <param name="cancellationToken">İptal tokenı</param>
    /// <param name="initiatedBy">
    /// İşlem kaydına (forecast_requests) yazılan başlatan: kullanıcı adı ya da iş adı (ForecastInitiators).
    /// Yalnızca tahmin üretilirse kullanılır; önbellekten dönen cevap işlem sayılmaz.
    /// </param>
    /// <param name="useSaved">
    /// Kullanıcı istekleri (maça tıklama, popüler maçlar, girişte ısıtma) için true: önbellekte yoksa veritabanındaki son tahmin döner; araştırma ve tahmin (Gemini) yalnızca maçın hiç tahmini yoksa çalışır.
    /// İşler (gece analizi, maç öncesi yenileme) false bırakır: önbellek düştüyse tahmin yeniden üretilir.
    /// </param>
    /// <param name="freshInputs">
    /// true ve refresh true ise maçın girdileri de önbellekten okunmaz (eksik oyuncu araması, kadro, oranlar, takım formu, puan durumu, hava): "Yeniden analiz et" butonu.
    /// İşler false bırakır; onlar yalnızca tahmini (ve maç öncesi yenilemede eksik oyuncu aramasını) yeniler. Canlı akış anahtarlarına (istatistik, olaylar, oyuncu puanları) dokunulmaz.
    /// </param>
    /// <returns>Tahmin (hakem fotoğrafı eklenmiş)</returns>
    public async Task<ForecastResult> GetForecastAsync(int fixtureId, bool refresh, CancellationToken cancellationToken, string? initiatedBy = null,
        bool useSaved = false, bool freshInputs = false) =>
        await WithRefereePhotoAsync(await GetForecastCoreAsync(fixtureId, refresh, initiatedBy, useSaved, freshInputs, cancellationToken), cancellationToken);

    /*
     * Hakem fotoğrafı gösterilirken eklenir (önbellekteki / kayıttaki tahmine yazılmaz): eski tahminlerde de görünür ve Wikidata sonucu ayrı önbellekte tutulduğu için hakem başına ayda en fazla birkaç istek yapılır. Fail-open.
     */
    private async Task<ForecastResult> WithRefereePhotoAsync(ForecastResult result, CancellationToken cancellationToken)
    {
        if (refereePhotos is null || result.Absences?.Referee is not { Photo: null } referee)
            return result;

        var photo = await refereePhotos.GetAsync(referee.Name, cancellationToken);

        return photo is null
            ? result
            : result with { Absences = result.Absences with { Referee = referee with { Photo = photo.Url, PhotoSource = photo.SourcePage } } };
    }

    private async Task<ForecastResult> GetForecastCoreAsync(int fixtureId, bool refresh, string? initiatedBy, bool useSaved,
        bool freshInputs, CancellationToken cancellationToken)
    {
        /*
         * Sonucun biçimi ya da prompt'un içeriği değişince sürüm artırılır; eski anahtarlı kayıtlar yok sayılır, süreleri dolunca silinir.
         * v6: eksik oyuncular API-Football yerine maç günü resmi açıklamalardan (AbsenceReport); sonuç alanı Absences.
         * v5: sonuca MissingPlayers eklendi (v4 kayıtlarında bu alan yok, ekran eksik oyuncu bölümünü gösteremez).
         * v4: prompt'a eksik oyuncular eklendi. v3: iki dilli metinler.
         */
        var key = CacheKey(fixtureId);
        if (!refresh)
        {
            /*
             * Kayıtlı tahmin önbelleğe geri yazılmaz: gece işi önbelleğe bakarak (force=false) maç günü yeniden üretir; yazılsaydı o maçı atlardı. Kapanmış maçta (bitti, 60. dk geçti) önbellekteki gibi gösterilmez.
             */
            var fromCache = await cache.GetAsync<ForecastResult>(key);
            var cached = fromCache ?? (useSaved ? await LoadSavedAsync(fixtureId, cancellationToken) : null);
            if (cached is not null)
            {
                await EnsureOpenAsync(cached.Match, cancellationToken);
                AppMetrics.ForecastServed(fromCache is not null ? AppMetrics.FromCache : AppMetrics.FromSaved);

                return await ViewedAsync(await WithFullCoachNamesAsync(WithSquadValues(cached), cancellationToken), initiatedBy);
            }
        }

        var fixtureLock = await LockFixtureAsync(fixtureId, cancellationToken);
        try
        {
            // Kilit beklenirken başka bir istek (ör. ön ısıtma) aynı tahmini üretip cache'e yazmış olabilir.
            if (!refresh)
            {
                var cached = await cache.GetAsync<ForecastResult>(key);
                if (cached is not null)
                {
                    await EnsureOpenAsync(cached.Match, cancellationToken);
                    AppMetrics.ForecastServed(AppMetrics.FromCache);

                    return await ViewedAsync(await WithFullCoachNamesAsync(WithSquadValues(cached), cancellationToken), initiatedBy);
                }
            }

            // Kilit alındıktan sonra silinir: aynı maçı aynı anda üreten başka bir istek silinen girdileri geri yazmasın.
            var evictInputs = refresh && freshInputs;
            if (evictInputs)
                await EvictMatchInputsAsync(fixtureId);

            var generated = await GenerateAsync(fixtureId, key, initiatedBy, evictInputs, cancellationToken);
            AppMetrics.ForecastServed(AppMetrics.Generated);

            return generated;
        }
        finally
        {
            await fixtureLock.DisposeAsync();
        }
    }

    public const string ClosedFinished = "finished";
    public const string ClosedCancelled = "cancelled";
    public const string ClosedLate = "late";
    public const string ClosedSuspended = "suspended";

    /*
     * Analizin kapalı olduğu maçlar (Gemini ve Google araması çalışmaz; ekranda maç olayları ve bir not görünür, kayıtlı analiz ayrıca istenince açılır: IsSavedPublic):
     * - finished: bitti (FT / AET / PEN / hükmen) ya da başlama saatinden 3 saat sonra hâlâ "NS" görünüyor (canlı takibi yok).
     * - cancelled: ertelendi, iptal edildi ya da yarıda kaldı (PST / CANC / ABD).
 * - suspended: maç kesildi / askıya alındı (INT / SUSP; hava, saha olayı vb.). Maç yeniden başlarsa durum 1H / 2H'ye döner ve kurallar yeniden uygulanır (ör. 60. dakika geçtiyse "late").
     * - late: ikinci yarıda 60. dakika geçti; uzatma, devre arası ve penaltılar dahil. Dakika bilinmiyorsa başlamadan bu yana geçen süreden (15 dk devre arası düşülerek) tahmin edilir.
     * Açıksa null. Frontend'deki karşılığı: MatchStatus analysisClosed.
     */
    public static string? ClosedReason(MatchSummary match, DateTimeOffset now)
    {
        var status = match.Status?.ToUpperInvariant();
        if (status is "PST" or "CANC" or "ABD")
            return ClosedCancelled;

        if (status is "INT" or "SUSP")
            return ClosedSuspended;

        if (MatchStatus.IsFinished(status) || MatchStatus.IsStaleNotStarted(status, match.Kickoff, now))
            return ClosedFinished;

        if (status is "ET" or "BT" or "P")
            return ClosedLate;

        if (status == "2H")
        {
            var minute = match.Elapsed ?? (int)(now - match.Kickoff).TotalMinutes - 15;
            if (minute > 60)
                return ClosedLate;
        }

        return null;
    }

    // Kayıtlı (maç öncesi) analiz herkese açık mı: maç bitti ya da 60. dakika geçti.
    public static bool IsSavedPublic(MatchSummary match, DateTimeOffset now) => ClosedReason(match, now) is ClosedFinished or ClosedLate;

    private static ForecastException Closed(MatchSummary match, string reason) => new(reason switch
    {
        ClosedCancelled => Lang.T("Bu maç ertelendi ya da iptal edildi; analiz yapılmaz.",
            "This match was postponed or cancelled; it is not analysed."),
        ClosedSuspended => Lang.T("Maç kesildi ya da askıya alındı; bu sırada analiz yapılmaz, eski analizler gösterilmez.",
            "The match is interrupted or suspended; it is not analysed meanwhile and earlier analyses are not shown."),
        ClosedLate => Lang.T("Maç 60. dakikayı geçti; yeni analiz yapılmaz.",
            "The match is past the 60th minute; it is not analysed again."),
        _ => Lang.T("Bu maç bitti; biten maçlar için yeni analiz yapılmaz.",
            "This match has finished; finished matches are not analysed again.")
    }, StatusCodes.Status409Conflict);

    /*
     * Önbellekteki tahmin dönmeden önce maçın analize kapanıp kapanmadığı kontrol edilir. Kayıttaki maç bilgisi üretim anının kopyasıdır; başlama saatinin üzerinden 60 dakika geçmediyse kapanamaz (ek istek yok). Geçtiyse güncel durum fikstürden alınır (canlıda 1 dk önbellekli); alınamazsa tahmin döner (fail-open).
     */
    private async Task EnsureOpenAsync(MatchSummary cachedMatch, CancellationToken cancellationToken)
    {
        var now = _clock.GetLocalNow();
        if (ClosedReason(cachedMatch, now) is { } known)
            throw Closed(cachedMatch, known);

        if (now - cachedMatch.Kickoff < TimeSpan.FromMinutes(60))
            return;

        MatchSummary? current;
        try
        {
            current = await odds.GetMatchAsync(cachedMatch.Id, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Current status for fixture {FixtureId} could not be checked.", cachedMatch.Id);

            return;
        }
        if (current is not null && ClosedReason(current, now) is { } reason)
            throw Closed(current, reason);
    }

    // Ana sayfa (öne çıkan maçlar): önbellekteki ya da kayıtlı tahmin (olasılıklar, yayıncı). AI çağrılmaz; tahmin yoksa null.
    public async Task<ForecastResult?> GetStoredForecastAsync(int fixtureId, CancellationToken cancellationToken) =>
        await cache.GetAsync<ForecastResult>(CacheKey(fixtureId)) ?? await LoadSavedAsync(fixtureId, cancellationToken);

    /*
     * Günlük AI çağrı sınırına (Ai:DailyCallLimit; 0 = sınırsız) ulaşıldı mı: bugün ai_usages'a yazılan çağrı sayısı (araştırma + tahmin + ikinci yarı, başarısızlar dahil).
     * Sayı veritabanından okunur (paneldeki "Çağrı" ile aynı; Redis sıfırlansa da kaybolmaz). Okunamazsa sınır yok sayılır (fail-open).
     */
    public async Task<bool> DailyCallLimitReachedAsync(CancellationToken cancellationToken)
    {
        var limit = aiOptions.Value.DailyCallLimit;
        if (limit <= 0)
            return false;

        try
        {
            return await usageStore.CallsTodayAsync(cancellationToken) >= limit;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Today's AI call count could not be read; continuing without the daily limit.");

            return false;
        }
    }

    /*
     * "Yeniden analiz et" için: maça ait önbellek girdileri silinir; bir sonraki toplama API-Football'dan ve Gemini araştırmasından taze gelir.
     * Silinen: maç, oranlar, resmi kadro, sakatlık listesi, eksik oyuncu raporları (ön bilgi ve maç günü). Canlı akış anahtarları (istatistik, olaylar, oyuncu puanları) ve tahmin anahtarı bırakılır.
     * Silme başarısız olursa (Redis hatası) eski girdilerle devam edilir (fail-open).
     */
    private async Task EvictMatchInputsAsync(int fixtureId) =>
        await RemoveKeysAsync([
            CacheKeys.Fixture(fixtureId),
            CacheKeys.Odds(fixtureId),
            CacheKeys.Lineups(fixtureId),
            CacheKeys.Injuries(fixtureId),
            CacheKeys.AbsencesPreliminary(fixtureId),
            CacheKeys.AbsencesMatchDay(fixtureId)
        ]);

    // Maçtan sonra bilinen takım ve lig düzeyindeki girdiler: form, sıradaki maçlar, kadro, teknik direktör, sezon istatistikleri, puan durumu, hakem için sezon maçları, hava.
    private async Task EvictTeamInputsAsync(MatchSummary match)
    {
        var keys = new List<string> { CacheKeys.Weather(match.Id, match.Kickoff) };
        foreach (var teamId in new[] { match.HomeTeamId, match.AwayTeamId }.OfType<int>())
        {
            keys.Add(CacheKeys.TeamRecent(teamId));
            keys.Add(CacheKeys.TeamNext(teamId));
            keys.Add(CacheKeys.Squad(teamId));
            keys.Add(CacheKeys.Coach(teamId));
            if (match.Season is { } season)
                keys.Add(CacheKeys.PlayerSeasonStats(teamId, season));
        }

        if (match is { HomeTeamId: { } homeId, AwayTeamId: { } awayId })
            keys.Add(CacheKeys.HeadToHead(homeId, awayId));

        if (match.LeagueId is { } leagueId && match.Season is { } leagueSeason)
        {
            keys.Add(CacheKeys.Standings(leagueId, leagueSeason));
            keys.Add(CacheKeys.SeasonFixtures(leagueId, leagueSeason));
        }

        await RemoveKeysAsync(keys);
    }

    private async Task RemoveKeysAsync(IEnumerable<string> keys)
    {
        try
        {
            foreach (var key in keys)
                await cache.RemoveAsync(key);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Cached inputs could not be cleared for re-analysis; continuing with the cached ones.");
        }
    }

    // Veritabanındaki son tahmin (önbellekten düşmüşse); okunamazsa null (fail-open).
    private async Task<ForecastResult?> LoadSavedAsync(int fixtureId, CancellationToken cancellationToken)
    {
        try
        {
            return await store.GetSavedAsync(fixtureId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Saved forecast for fixture {FixtureId} could not be loaded.", fixtureId);

            return null;
        }
    }

    /*
     * Formu API-Football'un oynanmış maçlarından günceller (RecentForm). Takım numarası bilinmiyorsa ya da istek başarısız olursa rapor olduğu gibi döner (Gemini'nin formu kalır). Rapor yoksa ve API verisi varsa yalnızca formu taşıyan "bilgi alınamadı" raporu oluşturulur (ekranda form satırı görünsün diye).
     */
    private async Task<AbsenceReport?> WithRecentFormAsync(MatchSummary match, AbsenceReport? report, CancellationToken cancellationToken)
    {
        if (match.HomeTeamId is null || match.AwayTeamId is null)
            return SquadValues.Apply(match, report);

        var home = RecentMatchesAsync(match.HomeTeamId, match.Id, cancellationToken);
        var away = RecentMatchesAsync(match.AwayTeamId, match.Id, cancellationToken);
        var homeNext = NextMatchesAsync(match.HomeTeamId, match.Id, cancellationToken);
        var awayNext = NextMatchesAsync(match.AwayTeamId, match.Id, cancellationToken);
        var standings = StandingsAsync(match, cancellationToken);
        var homePlayers = PlayerStatsAsync(match.HomeTeamId, match, cancellationToken);
        var awayPlayers = PlayerStatsAsync(match.AwayTeamId, match, cancellationToken);
        var withForm = ApplyRecentForm(match, report, await home, await away, await standings, await homeNext, await awayNext);

        return WithKeyPlayers(match, withForm, await homePlayers, await awayPlayers);
    }

    // Takım oyuncularının sezon istatistiği (gerekçe kartı); sezon / takım bilinmiyorsa ya da istek başarısızsa boş (fail-open).
    private async Task<IReadOnlyList<PlayerSeasonStats>> PlayerStatsAsync(int? teamId, MatchSummary match, CancellationToken cancellationToken)
    {
        if (teamId is not { } id || match.Season is not { } season)
            return [];

        return await FailOpenAsync(() => odds.GetPlayerSeasonStatsAsync(id, season, cancellationToken), "player stats", match.Id) ?? [];
    }

    // Teknik direktör kaydı (yeni hoca notu için): önce lig sayfaları, yoksa API-Football (önbellek 1 gün); takım bilinmiyorsa ya da istek başarısızsa null (fail-open).
    private async Task<TeamCoachRecord?> CoachRecordAsync(MatchSummary match, string team, int? teamId, CancellationToken cancellationToken)
    {
        if (await PageCoachAsync(match, team, cancellationToken) is { } page)
            return new TeamCoachRecord(page.Coach, page.Since, []);

        return teamId is { } id ? await FailOpenAsync(() => odds.GetCoachRecordAsync(id, cancellationToken), "coach record", match.Id) : null;
    }

    // Türkiye liglerinde takımın maç günündeki hocası lig sayfalarından (CoachPages); takım orada yoksa null.
    private async Task<CoachPages.Entry?> PageCoachAsync(MatchSummary match, string team, CancellationToken cancellationToken) =>
        coachPages is null ? null : await coachPages.FindAsync(match, team, cancellationToken);

    // Öne çıkan oyuncular form satırına eklenir (yalnızca formu olan takıma; form satırı yoksa eklenmez).
    private static AbsenceReport? WithKeyPlayers(MatchSummary match, AbsenceReport? report,
        IReadOnlyList<PlayerSeasonStats> home, IReadOnlyList<PlayerSeasonStats> away)
    {
        if (report?.Form is not { Count: > 0 } form || (home.Count == 0 && away.Count == 0))
            return report;

        return report with
        {
            Form = form.Select(f =>
                f.Team == match.HomeTeam && home.Count > 0 ? f with { KeyPlayers = RecentForm.KeyPlayers(home) }
                : f.Team == match.AwayTeam && away.Count > 0 ? f with { KeyPlayers = RecentForm.KeyPlayers(away) }
                : f).ToList()
        };
    }

    /*
     * Resmi 11'de olmayan düzenli oyuncular (RecentForm.RestedRegulars) form satırına yazılır; resmi 11 ya da düzenli oyuncular bilinmiyorsa satır değişmez. Okumada her seferinde yeniden hesaplanır (resmi 11 sonradan açıklanabilir).
     */
    private static AbsenceReport? WithRotation(MatchSummary match, AbsenceReport? report, IReadOnlyList<TeamLineup>? lineups)
    {
        if (report?.Form is not { Count: > 0 } form || lineups is not { Count: > 0 })
            return report;

        return report with
        {
            Form = form.Select(f => RecentForm.RestedRegulars(f, lineups.FirstOrDefault(l => l.Team == f.Team),
                    report.Players.Where(p => p.Team == f.Team)) is { } rested
                ? f with { RestedRegulars = rested }
                : f).ToList()
        };
    }

    // Takımın oynanacak sonraki maçları; takım numarası yoksa ya da istek başarısızsa boş (fail-open).
    private async Task<IReadOnlyList<TeamNextMatch>> NextMatchesAsync(int? teamId, int fixtureId, CancellationToken cancellationToken)
    {
        if (teamId is not { } id)
            return [];

        return await FailOpenAsync(() => odds.GetNextMatchesAsync(id, cancellationToken), "next matches", fixtureId) ?? [];
    }

    // Maçın liginin puan durumu (sıra, iç saha / deplasman ortalamaları için); yoksa ya da istek başarısızsa null (fail-open).
    private Task<LeagueStandings?> StandingsAsync(MatchSummary match, CancellationToken cancellationToken) =>
        FailOpenAsync(() => odds.GetStandingsAsync(match, cancellationToken), "standings", match.Id);

    // Takımın oynanmış son maçları; takım numarası yoksa ya da istek başarısızsa boş (fail-open).
    private async Task<IReadOnlyList<TeamRecentMatch>> RecentMatchesAsync(int? teamId, int fixtureId, CancellationToken cancellationToken)
    {
        if (teamId is not { } id)
            return [];

        return await FailOpenAsync(() => odds.GetRecentMatchesAsync(id, cancellationToken), "form", fixtureId) ?? [];
    }

    /*
     * Form API-Football'dan: son 5 maç ve dinlenme (RecentForm, takımın oynanmış maçları), sıra ve iç saha / deplasman ortalamaları (StandingsForm, puan durumu). Veri yoksa Gemini'nin bulduğu (son 5, son maç) olduğu gibi kalır.
     */
    private static AbsenceReport? ApplyRecentForm(MatchSummary match, AbsenceReport? report,
        IReadOnlyList<TeamRecentMatch> home, IReadOnlyList<TeamRecentMatch> away, LeagueStandings? standings = null,
        IReadOnlyList<TeamNextMatch>? homeNext = null, IReadOnlyList<TeamNextMatch>? awayNext = null) =>
        // Kadro değeri statik dosyadan (SquadValues) form satırına eklenir; prompt'a yalnızca UEFA maçlarında girer.
        SquadValues.Apply(match, ApplyApiForm(match, report, home, away, standings, homeNext ?? [], awayNext ?? []));

    private static AbsenceReport? ApplyApiForm(MatchSummary match, AbsenceReport? report,
        IReadOnlyList<TeamRecentMatch> home, IReadOnlyList<TeamRecentMatch> away, LeagueStandings? standings,
        IReadOnlyList<TeamNextMatch> homeNext, IReadOnlyList<TeamNextMatch> awayNext)
    {
        if (home.Count == 0 && away.Count == 0 && standings is null)
            return report;

        var form = (report?.Form ?? []).ToList();
        void Set(string team, int? teamId, IReadOnlyList<TeamRecentMatch> recent, IReadOnlyList<TeamNextMatch> next, bool isHome)
        {
            var i = form.FindIndex(f => f.Team == team);
            var withRecent = RecentForm.ApplyStreaks(RecentForm.Apply(i >= 0 ? form[i] : null, team, recent, match.Kickoff), team, isHome, recent, match.Kickoff);
            var updated = StandingsForm.Apply(withRecent, team, teamId, standings, isHome);
            if (updated is null)
                return;

            if (RecentForm.NextMatch(next, match) is { } nextMatch)
                updated = updated with { NextMatch = nextMatch };

            if (i >= 0)
                form[i] = updated;
            else
                form.Insert(Math.Min(isHome ? 0 : 1, form.Count), updated);
        }
        Set(match.HomeTeam, match.HomeTeamId, home, homeNext, true);
        Set(match.AwayTeam, match.AwayTeamId, away, awayNext, false);
        // Eleme turunda iki ayaklı eşleşmenin ilk maçı (ev sahibinin satırında; prompt "Önceki karşılaşma" olarak yazar).
        var homeIndex = form.FindIndex(f => f.Team == match.HomeTeam);
        if (homeIndex >= 0 && RecentForm.FirstLeg(match, home) is { } firstLeg)
            form[homeIndex] = form[homeIndex] with { PreviousMeeting = firstLeg };

        return (report ?? AbsenceReport.UnavailableReport()) with { Form = form };
    }

    /*
     * İkinci yarı analizi (ForecastResult.SecondHalf). Kurallar:
     * - Bir kez: maçın tahmininde zaten varsa olduğu gibi döner; yeniden üretilmez (kim isterse istesin).
     * - Yalnızca devre arasında (durum HT) üretilir. Önce: "devre arasında açılır"; sonra (2. yarı, bitmiş): üretilmediyse "yalnızca devre arasında üretilir" (409).
     * - Maç öncesi tahmin gerekir (başlangıç noktası): önbellekte ya da veritabanında yoksa 409; burada yeni maç analizi başlatılmaz.
     * - Girdi: güncel maç (devre arası skoru), ilk yarı istatistikleri ve olayları (alınamazsa onlarsız), maç öncesi tahmin.
     *   AI çağrısı AiUsagePurpose.SecondHalf olarak kaydedilir; sonuç tahminle birlikte önbelleğe ve veritabanına yazılır, işlem kaydı Kind = SecondHalf.
     * - Aynı maç için eşzamanlı istekler (kullanıcılar + HalfTimeAnalysisJob) maç kilidiyle tek üretime iner.
     */
    public async Task<ForecastResult> GetSecondHalfAsync(int fixtureId, string? initiatedBy, CancellationToken cancellationToken)
    {
        var opt = forecastOptions.Value;
        if (!opt.SecondHalf)
            throw new ForecastException(Lang.T("İkinci yarı analizi kapalı.", "Second-half analysis is disabled."), StatusCodes.Status404NotFound);

        var key = CacheKey(fixtureId);
        var fixtureLock = await LockFixtureAsync(fixtureId, cancellationToken);
        try
        {
            var baseline = await cache.GetAsync<ForecastResult>(key) ?? await LoadSavedAsync(fixtureId, cancellationToken);
            if (baseline?.SecondHalf is not null)
                return baseline;

            var match = await odds.GetMatchAsync(fixtureId, cancellationToken)
                        ?? throw new ForecastException(Lang.T("Maç bulunamadı.", "Match not found."), StatusCodes.Status404NotFound);
            if (!string.Equals(match.Status, "HT", StringComparison.OrdinalIgnoreCase))
                throw new ForecastException(match.Status is "NS" or "TBD" or "1H"
                    ? Lang.T("İkinci yarı analizi devre arasında açılır.", "Second-half analysis opens at half-time.")
                    : Lang.T("İkinci yarı analizi yalnızca devre arasında üretilir; bu maç için üretilmedi.",
                        "Second-half analysis is only produced at half-time; it was not produced for this match."),
                    StatusCodes.Status409Conflict);

            if (baseline is null)
                throw new ForecastException(Lang.T(
                    "Bu maçın maç öncesi analizi yok; ikinci yarı analizi bunun üzerine kurulur.",
                    "This match has no pre-match analysis; the second-half analysis builds on it."), StatusCodes.Status409Conflict);

            var stats = await FailOpenAsync(() => odds.GetStatisticsAsync(match, cancellationToken), "statistics", fixtureId);
            var events = await FailOpenAsync(() => odds.GetEventsAsync(match, cancellationToken), "events", fixtureId) ?? [];
            var raw = (await CallAiAsync(fixtureId, SecondHalfPrompt.System, SecondHalfPrompt.BuildUser(match, baseline, stats, events),
                AiUsagePurpose.SecondHalf, cancellationToken)).Text;

            SecondHalfBuilder.AiResponse parsed;
            try
            {
                parsed = SecondHalfBuilder.Parse(raw);
            }
            catch (JsonException ex)
            {
                logger.LogWarning(ex, "Second-half AI response could not be read for fixture {FixtureId}. Raw: {Raw}", fixtureId, raw);
                throw new ForecastException(Lang.T("Yapay zeka geçerli bir ikinci yarı analizi üretmedi, tekrar deneyin.",
                    "The AI did not produce a valid second-half analysis, please try again."));
            }

            var secondHalf = SecondHalfBuilder.Build(parsed, match.HalftimeHome ?? match.HomeGoals ?? 0, match.HalftimeAway ?? match.AwayGoals ?? 0,
                stats, opt, _clock.GetLocalNow());
            var result = baseline with { SecondHalf = secondHalf };
            await cache.SetAsync(key, result, TimeSpan.FromMinutes(Math.Max(1, aiOptions.Value.CacheMinutes)));
            await SaveAsync(result, ForecastRequestInfo.New(initiatedBy, ForecastRequestKind.SecondHalf));

            return result;
        }
        finally
        {
            await fixtureLock.DisposeAsync();
        }
    }

    /*
     * Form satırlarına son 5 maçın xG ortalaması (RecentXg). Maç başına bir istek, biten maç için kalıcı önbellekli; kota ya da ağ hatasında xG'siz devam edilir.
     * İki takım paralel; takımın maçları sırayla (sağlayıcıya aynı anda yığılmasın).
     */
    private async Task<AbsenceReport?> WithRecentXgAsync(MatchSummary match, AbsenceReport? report,
        IReadOnlyList<TeamRecentMatch> home, IReadOnlyList<TeamRecentMatch> away, CancellationToken cancellationToken)
    {
        if (report is null || !forecastOptions.Value.RecentXg)
            return report;

        async Task<RecentXg.Result?> Average(int? teamId, IReadOnlyList<TeamRecentMatch> recent) =>
            teamId is { } id
                ? await FailOpenAsync(() => RecentXg.AverageAsync(id, match.Kickoff, recent, fixtureId => odds.GetMatchXgAsync(fixtureId, cancellationToken)),
                    "recent-xg", match.Id)
                : null;

        var homeXg = Average(match.HomeTeamId, home);
        var awayXg = Average(match.AwayTeamId, away);
        var results = new Dictionary<string, RecentXg.Result?> { [match.HomeTeam] = await homeXg, [match.AwayTeam] = await awayXg };
        var form = (report.Form ?? []).Select(f => results.TryGetValue(f.Team, out var r) && r is { } x
            ? f with { XgFor = x.For, XgAgainst = x.Against, XgMatches = x.Matches }
            : f).ToList();

        return report with { Form = form };
    }

    // Yardımcı veri (istatistik, olay, form) alınamazsa onsuz devam edilir.
    private async Task<T?> FailOpenAsync<T>(Func<Task<T>> load, string what, int fixtureId)
    {
        try
        {
            return await load();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Optional data ({What}) for fixture {FixtureId} could not be loaded.", what, fixtureId);

            return default;
        }
    }

    /*
     * Önbellekten verilen hazır tahmin, kullanıcı ya da misafir istediyse görüntüleme olarak kaydedilir (forecast_requests, Kind = View). İşlerin (gece, maç öncesi, ön ısıtma) okumaları kaydedilmez. Kayıt hatası cevabı engellemez (fail-open).
     */
    private async Task<ForecastResult> ViewedAsync(ForecastResult cached, string? initiatedBy)
    {
        if (ForecastInitiators.IsJob(initiatedBy))
            return cached;

        try
        {
            await store.SaveViewAsync(new ForecastView(cached.Match.Id, cached.Match.Kickoff), ForecastRequestInfo.New(initiatedBy),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Forecast view for fixture {FixtureId} could not be recorded.", cached.Match.Id);
        }

        return cached;
    }

    // Tarafsız saha ev sahibi avantajını kaldırır, seyircisiz maç azaltır; aradaki maçlar ve derbi de beklentiye işlenir.
    private static GoalBaseline? WithSetting(GoalBaseline? baseline, MatchSummary match, MatchNotes.Setting setting, ForecastOptions opt)
    {
        if (setting.Neutral)
            baseline = baseline?.WithHomeAdvantage(0, "tarafsız saha: ev sahibi avantajı çıkarıldı");
        else if (setting.ClosedDoors)
            baseline = baseline?.WithHomeAdvantage(VenueEffect.ClosedDoorsShare, "seyircisiz maç: ev sahibi avantajı azaltıldı");

        baseline = baseline?.WithHeadToHead(HeadToHead.Factor(setting.Meetings, match, opt.HeadToHeadWeight));

        return setting.Derby ? baseline?.WithDerby(opt.DerbyCardFactor) : baseline;
    }

    // Tahminin yanındaki ek bilgiler; olasılıkları değiştirmez. Alınamazsa tahmin onsuz döner.
    private async Task<MatchInsights?> InsightsAsync(MatchSummary match, MatchProjection projection, AbsenceReport absences, IReadOnlyList<TeamLineup> lineups,
        IReadOnlyList<TeamStakes> stakes, bool derby, string? baselineSource, AiScoreline? ownScore,
        (IReadOnlyList<PlayerSeasonStats> Home, IReadOnlyList<PlayerSeasonStats> Away) players, (IReadOnlyList<TeamRecentMatch> Home, IReadOnlyList<TeamRecentMatch> Away) recent,
        (IReadOnlyList<TeamNextMatch> Home, IReadOnlyList<TeamNextMatch> Away) next, ForecastOptions opt, CancellationToken cancellationToken)
    {
        InsightSide Side(string team, int? teamId, StatMetric goals, IReadOnlyList<PlayerSeasonStats> squad, IReadOnlyList<TeamRecentMatch> played, IReadOnlyList<TeamNextMatch> upcoming)
        {
            var lineup = lineups.FirstOrDefault(l => l.Team == team);
            int? rested = ScorerChances.Starters(lineup) is not null && squad.Count > 0
                ? absences.Form?.FirstOrDefault(f => f.Team == team)?.RestedRegulars?.Count ?? 0
                : null;

            var probable = rested is null
                ? RecentForm.RestedRegulars(absences.Form?.FirstOrDefault(f => f.Team == team), absences.Lineups?.FirstOrDefault(l => l.Team == team),
                    absences.Players.Where(p => p.Team == team), TeamLineup.Probable)?.Count
                : null;

            return new InsightSide(team, teamId, projection.Lambdas[goals], squad, lineup, played, upcoming, rested, probable);
        }

        return await FailOpenAsync(async () =>
        {
            var home = Side(match.HomeTeam, match.HomeTeamId, StatMetric.HomeGoals, players.Home, recent.Home, next.Home);
            var away = Side(match.AwayTeam, match.AwayTeamId, StatMetric.AwayGoals, players.Away, recent.Away, next.Away);
            // Son maçların istatistiği xG için alındı; önbellekten okunur.
            Task<MatchXg?> Stats(int id) => FailOpenAsync(() => odds.GetMatchXgAsync(id, cancellationToken), "set pieces", match.Id);
            Task<GoalTypes?> Goals(InsightSide side) => goalTypePages is null
                ? Task.FromResult<GoalTypes?>(null)
                : goalTypePages.FindAsync(side.Team, RecentForm.LastLeagueMatch(side.Recent, match.Kickoff)?.LeagueId, cancellationToken);
            TeamPenalties? Penalties(string team) => absences.Penalties?.FirstOrDefault(p => p.Team == team);
            var setPieces = new[]
            {
                await SetPieces.OfAsync(home, match.Kickoff, Stats, await Goals(home), Penalties(home.Team)),
                await SetPieces.OfAsync(away, match.Kickoff, Stats, await Goals(away), Penalties(away.Team))
            };
            var own = aiOptions.Value.CurrentModel().Provider;
            // Skor asıl tahminin cevabından; Groq ve Ollama kartta gösterilmez.
            List<AiScore> scores = own is AiScore.Gemini or AiScore.Claude && ownScore is { Home: int homeScore and >= 0 and <= MaxAiGoals, Away: int awayScore and >= 0 and <= MaxAiGoals }
                ? [new AiScore(own, homeScore, awayScore)]
                : [];
            // Diğer modellerin skoru basından (kaynağıyla); asıl tahmini yapan modelde kendi cevabı geçerlidir.
            var known = ScoreNews.Merge(scores, absences.AiScores ?? []);

            return new MatchInsights(ScorerChances.Top(home, away, absences.Players), PlayerImpacts.Of(home, away, absences.Players, opt.AbsenceWeight, opt.DixonColesRho),
                known, CupRotations.Of(match, home, away, derby), stakes, setPieces.OfType<SetPieceStrength>().ToList(),
                ForecastRanges.Of(home.Goals, away.Goals, opt.DixonColesRho, baselineSource, lineups.Count >= 2));
        }, "insights", match.Id);
    }

    private const int MaxAiGoals = 9;

    // Resmi 11 açıklandıysa 11'in gücü, açıklanmadıysa kesin eksiklerin payı.
    private static double AttackFactor(string team, AbsenceReport absences, IReadOnlyList<TeamLineup> lineups, IReadOnlyList<PlayerSeasonStats> players, ForecastOptions opt) =>
        (opt.LineupWeight > 0 ? LineupStrength.Factor(lineups.FirstOrDefault(l => l.Team == team), players, opt.LineupWeight) : null)
        ?? AbsenceImpact.GoalFactor(absences.Players, team, opt.AbsenceWeight);

    // Takımın kaleci ve savunma eksikleri: rakibinin gol beklentisinin çarpanı.
    private static double ConcedeFactor(string team, AbsenceReport absences, IReadOnlyList<TeamLineup> lineups, IReadOnlyList<PlayerSeasonStats> players, ForecastOptions opt) =>
        AbsenceImpact.OpponentFactor(absences.Players, team, opt.KeeperAbsenceWeight, opt.DefenceAbsenceWeight,
            LineupStrength.KeeperRested(lineups.FirstOrDefault(l => l.Team == team), players));

    private async Task<ForecastResult> GenerateAsync(int fixtureId, string key, string? initiatedBy, bool evictInputs, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(fixtureId, cancellationToken);
        if (match is null)
        {
            logger.LogWarning("Fixture {FixtureId} not found.", fixtureId);
            throw new ForecastException(Lang.T("Maç bulunamadı.", "Match not found."), StatusCodes.Status404NotFound);
        }

        // Bitmiş / ertelenmiş / 60. dakikayı geçmiş maçta Gemini ve arama hiç çağrılmaz.
        if (ClosedReason(match, _clock.GetLocalNow()) is { } reason)
            throw Closed(match, reason);

        // Günlük AI çağrı sınırı (Ai:DailyCallLimit): dolunca yeni analiz üretilmez. Admin'in "Yeniden analiz et"i (evictInputs) sınırdan etkilenmez.
        if (!evictInputs && await DailyCallLimitReachedAsync(cancellationToken))
            throw new ForecastException(
                Lang.T("Bugünkü AI analiz kapasitesi doldu. Hazır tahminler görünmeye devam eder; yeni analizler yarın açılır.",
                    "Today's AI analysis capacity has been reached. Ready forecasts remain available; new analyses open tomorrow."),
                StatusCodes.Status429TooManyRequests);

        // Türkiye lig ve kupa maçlarında hakem TFF'nin atamasıdır: araştırma, hakem özeti ve prompt bu adı kullanır.
        var officials = await OfficialsAsync(match, cancellationToken);
        if (officials is not null)
            match = match with { Referee = officials.Referee, RefereeCountry = RefereePages.Country };

        // "Yeniden analiz et": takım ve lig düzeyindeki girdiler de (form, sıradaki maçlar, kadro, puan durumu, hava) yeniden toplanır.
        if (evictInputs)
            await EvictTeamInputsAsync(match);

        /*
         * Birbirinden bağımsız veriler aynı anda istenir (hepsi fail-open: hata olursa o bilgi olmadan devam edilir). En uzunu Gemini araştırmasıdır (web araması); diğerleri onun süresi içinde biter. AI çağrısı yalnızca prompt'a girenleri bekler (araştırma + form, resmi 11, hava); teknik direktör ve piyasa oranları AI çalışırken tamamlanır.
         */
        var absencesTask = GetAbsencesAsync(match, cancellationToken);
        var homeRecentTask = RecentMatchesAsync(match.HomeTeamId, match.Id, cancellationToken);
        var awayRecentTask = RecentMatchesAsync(match.AwayTeamId, match.Id, cancellationToken);
        var homeNextTask = NextMatchesAsync(match.HomeTeamId, match.Id, cancellationToken);
        var awayNextTask = NextMatchesAsync(match.AwayTeamId, match.Id, cancellationToken);
        var homePlayersTask = PlayerStatsAsync(match.HomeTeamId, match, cancellationToken);
        var awayPlayersTask = PlayerStatsAsync(match.AwayTeamId, match, cancellationToken);
        var standingsTask = StandingsAsync(match, cancellationToken);
        // İki takımın aradaki maçları, ev sahibinin gözünden.
        var meetingsTask = MeetingsAsync();
        async Task<IReadOnlyList<TeamRecentMatch>> MeetingsAsync() =>
            match is { HomeTeamId: { } homeId, AwayTeamId: { } awayId }
                ? await FailOpenAsync(() => odds.GetHeadToHeadAsync(homeId, awayId, cancellationToken), "head to head", match.Id) ?? []
                : [];
        // Hakemin bu sezonki maçları (API-Football; maç türü için puan durumunu bekler).
        var refereeTask = RefereeRecordAsync();
        async Task<RefereeRecord?> RefereeRecordAsync() =>
            await FailOpenAsync(async () => await RefereeRecordBuilder.LoadAsync(odds, match, await standingsTask, cancellationToken, logger), "referee record", match.Id);
        var lineupsTask = GetOfficialLineupsAsync(match, _clock.GetLocalNow(), cancellationToken);
        // Başlama saatindeki hava (stat şehri); alınamazsa null, tahmin havasız üretilir.
        var weatherTask = weather is null ? Task.FromResult<MatchWeather?>(null) : weather.GetAsync(match, cancellationToken);
        // Teknik direktör resmi 11 varsa ondan (maça özel), yoksa API-Football'un teknik direktör kaydından.
        var coachesTask = CoachesAfterLineupsAsync();
        async Task<MatchCoaches?> CoachesAfterLineupsAsync() => await GetCoachesAsync(match, await lineupsTask, cancellationToken);
        // Maç öncesi yenilemede oran önbelleği atlanır: resmi 11 sonrası güncel oran alınır (1 API-Football isteği; oran hareketi için).
        if (initiatedBy == ForecastInitiators.PreMatch)
            await cache.RemoveAsync(CacheKeys.Odds(fixtureId));

        var marketTask = GetMarketOddsAsync(fixtureId, cancellationToken);
        var opt = forecastOptions.Value;
        // Sezon verisinden beklenti (son maç ağırlığı, xG, Elo, korner / kart); alınamazsa puan durumundan hesaplanır.
        var ratingsTask = SeasonBaselineAsync();
        async Task<GoalBaseline?> SeasonBaselineAsync() =>
            opt is { GoalBaseline: true, SeasonRatings: true }
                ? await FailOpenAsync(async () => await SeasonRatingsLoader.LoadAsync(odds, match, await homeRecentTask, await awayRecentTask, opt, cancellationToken),
                    "season ratings", match.Id)
                : null;
        var homeCoachTask = CoachRecordAsync(match, match.HomeTeam, match.HomeTeamId, cancellationToken);
        var awayCoachTask = CoachRecordAsync(match, match.AwayTeam, match.AwayTeamId, cancellationToken);
        var tripTask = AwayTripKmAsync();
        async Task<double?> AwayTripKmAsync() =>
            weather is not null && (match.VenueCity ?? RecentForm.HomeCity(await homeRecentTask)) is { } venue
            && RecentForm.HomeCity(await awayRecentTask) is { } from && !string.Equals(from, venue, StringComparison.OrdinalIgnoreCase)
                ? await FailOpenAsync(() => weather.DistanceKmAsync(from, venue, cancellationToken), "away trip", match.Id)
                : null;

        /*
         * Form (son 5 maç, son maç tarihi, sıra, iç saha / deplasman ortalamaları, sonraki maç) API-Football'dan; prompt'a da bu girer.
         * Resmi 11 açıklandıysa düzenli oyunculardan 11'de olmayanlar (rotasyon) da form satırına yazılır.
         */
        var lineups = await lineupsTask;
        // Eksik listesi araştırma anındandır: resmi kadroda olan oyuncu prompt'a eksik olarak girmez.
        var withForm = ApplyRecentForm(match, OfficialSquad.Reconcile(RefereePages.WithOfficials(await absencesTask, officials), lineups), await homeRecentTask, await awayRecentTask, await standingsTask,
            await homeNextTask, await awayNextTask);
        withForm = await WithRecentXgAsync(match, withForm, await homeRecentTask, await awayRecentTask, cancellationToken);
        var absences = WithRotation(match, WithKeyPlayers(match, withForm, await homePlayersTask, await awayPlayersTask), lineups)
                       ?? AbsenceReport.UnavailableReport();
        // Eksik oyuncuların gol ve süre payı: prompt'a yazılır, kesin eksiklerinki takımın gol beklentisinden düşülür.
        absences = absences with
        {
            Players = AbsenceImpact.WithShares(AbsenceImpact.WithShares(absences.Players, match.HomeTeam, await homePlayersTask), match.AwayTeam, await awayPlayersTask)
        };
        var conditions = await weatherTask;
        // Veriye dayalı beklenti: prompt'a başlangıç noktası olarak girer, modelin değeri ondan en fazla maxDeviation sapar (kupa hesabı daha kaba, payı daha geniş).
        var baseline = opt.GoalBaseline ? await ratingsTask ?? GoalBaseline.From(await standingsTask, match, opt) : null;
        // Maçın ortamı: tarafsız saha ve seyircisiz maçta ev sahibi avantajı, derbide kart, aradaki maçlar.
        var setting = new MatchNotes.Setting(Derbies.IsDerby(match.HomeTeamId, match.AwayTeamId), VenueEffect.IsNeutral(match, await homeRecentTask),
            absences.ClosedDoors == true, await meetingsTask);
        baseline = WithSetting(baseline, match, setting, opt);
        // İki maçlı UEFA eşleşmesinin rövanşında ilk maçta geride kalan takım daha çok gol atar.
        var firstLeg = RecentForm.FirstLeg(match, await homeRecentTask);
        var (homeSecondLeg, awaySecondLeg) = SecondLeg.Factors(match, firstLeg, await homeNextTask, opt.SecondLegWeight);
        baseline = baseline?.WithSecondLeg(homeSecondLeg, awaySecondLeg);
        // Şampiyonluğu garantileyen takım daha çok gol yer; diğer durumlar yalnızca gösterilir.
        var stakes = SeasonStakes.Of(match, await standingsTask);
        baseline = baseline?.WithChampion(SeasonStakes.ConcedeFactor(stakes, match.AwayTeam, match.LeagueId), SeasonStakes.ConcedeFactor(stakes, match.HomeTeam, match.LeagueId));
        // Eksikler ve resmi 11: hücum etkisi takımın kendi golüne, kaleci / savunma eksiği rakibin golüne.
        baseline = baseline?.WithAbsences(
            AttackFactor(match.HomeTeam, absences, lineups, await homePlayersTask, opt) * ConcedeFactor(match.AwayTeam, absences, lineups, await awayPlayersTask, opt),
            AttackFactor(match.AwayTeam, absences, lineups, await awayPlayersTask, opt) * ConcedeFactor(match.HomeTeam, absences, lineups, await homePlayersTask, opt));
        var maxDeviation = baseline?.Source == GoalBaselineSource.Cup ? opt.GoalBaselineCupMaxDeviation : opt.GoalBaselineMaxDeviation;
        var notes = MatchNotes.Build(match,
            new MatchNotes.Side(match.HomeTeam, await homeRecentTask, await homePlayersTask, await homeCoachTask, absences.Penalties?.FirstOrDefault(p => p.Team == match.HomeTeam)),
            new MatchNotes.Side(match.AwayTeam, await awayRecentTask, await awayPlayersTask, await awayCoachTask, absences.Penalties?.FirstOrDefault(p => p.Team == match.AwayTeam)),
            absences.Players, await tripTask, setting);
        var raw = (await CallAiAsync(fixtureId,
            ForecastPrompt.BuildUser(match, absences, lineups, conditions, await refereeTask, baseline, maxDeviation, opt.StatsMaxDeviation, notes),
            cancellationToken)).Text;
        var response = Parse(raw);
        if (baseline is not null)
            response = baseline.Anchor(response, maxDeviation, opt.StatsMaxDeviation);

        var modelProjection = ProjectionBuilder.Build(response, opt, logger);
        // Gol beklentisi piyasayla küçük ağırlıkla karıştırılır, ilk yarı 1/X/2 harmanlanır (tahmin seçiminden önce); oran yoksa model olduğu gibi kalır.
        var marketOdds = await marketTask;
        var blended = MarketBlender.BlendGoals(response, marketOdds, opt.ResultMarketWeight, opt.DixonColesRho);
        var projection = MarketBlender.BlendFirstHalf(ReferenceEquals(blended, response) ? modelProjection : ProjectionBuilder.Build(blended, opt, logger),
            marketOdds, opt.MarketWeight);
        // Kupada turu geçme olasılığı (uzatma ve penaltılar dahil); yalnızca turu belirleyen maçta.
        if (Qualification.Decides(match, firstLeg, await homeNextTask))
            projection = projection with
            {
                Outcomes = Qualification.Apply(projection.Outcomes, Qualification.Home(projection.Lambdas[StatMetric.HomeGoals], projection.Lambdas[StatMetric.AwayGoals],
                    opt.DixonColesRho, firstLeg is { GoalsFor: { } scored, GoalsAgainst: { } conceded } ? scored - conceded : 0))
            };

        // Geçmiş isabete göre olasılık düzeltmesi (ForecastCalibration); kapalıysa ya da kurulamazsa düzeltme yok.
        var calibration = calibrationStore is null ? ForecastCalibration.Empty : await calibrationStore.GetAsync(cancellationToken);
        var predictions = PredictionSelector.Select(projection, opt, calibration.Count > 0 ? calibration : null);

        if (predictions.Count == 0)
        {
            logger.LogWarning("No predictions could be selected for fixture {Id}. Raw: {Raw}", fixtureId, raw);
            throw new ForecastException(Lang.T("Yapay zeka geçerli bir tahmin üretmedi, tekrar deneyin.", "The AI did not produce a valid forecast, please try again."));
        }

        // Karşılaştırma tablosu harmanlanmamış model değerleriyle (İY satırlarında model / piyasa / harman ayrı görünsün).
        var market = MarketBlender.Compare(modelProjection, marketOdds, opt.MarketWeight);
        var result = new ForecastResult(match, LocalizedText.Of(response.Summary, response.SummaryEn), projection.Outcomes, projection.Stats,
            predictions, _clock.GetLocalNow(), absences, market, await coachesTask, lineups.Count > 0 ? lineups : null,
            Weather: conditions, Version: ForecastVersions.Of(calibration.Count > 0, baseline is not null));
        result = result with
        {
            Insights = await InsightsAsync(match, projection, absences, lineups, stakes, setting.Derby, baseline?.Source, response.Score,
                (await homePlayersTask, await awayPlayersTask), (await homeRecentTask, await awayRecentTask),
                (await homeNextTask, await awayNextTask), opt, cancellationToken)
        };
        // İkinci yarı analizi bir kez üretilir: tahmin sonradan yeniden üretilse (ör. yenile) de korunur.
        var earlier = await cache.GetAsync<ForecastResult>(key);
        if (earlier is { SecondHalf: { } secondHalf })
            result = result with { SecondHalf = secondHalf };

        // Araştırma yeniden yapılınca (ön bilgi => maç günü, yeniden analiz) kanal bu kez bulunamadıysa önceki tahmindeki kanal korunur; boş değer bulunmuş kanalı silmesin.
        if (result.Absences is { Broadcast: null } report
            && (earlier ?? await LoadSavedAsync(fixtureId, cancellationToken))?.Absences?.Broadcast is { } channel)
            result = result with { Absences = report with { Broadcast = channel } };

        // Maç öncesi yenilemede önceki tahmin saklanır (ekranda "tahmin değişti" notu, favorilere bildirim: ForecastChange).
        if (initiatedBy == ForecastInitiators.PreMatch && (earlier ?? await LoadSavedAsync(fixtureId, cancellationToken)) is { } previous)
            result = result with
            {
                Previous = new PreviousForecast(previous.GeneratedAt, previous.Outcomes),
                Market = OddsMovement.Apply(result.Market, previous.Market, previous.GeneratedAt)
            };

        await cache.SetAsync(key, result, ForecastCacheTtl(match, absences, _clock.GetLocalNow().DateTime));
        // Maç öncesi yenileme mevcut tahmini ezer (forecasts tek satır, Redis aynı anahtar) ve yeni tahmin sayılmaz: işlem kaydı Refresh türünde yazılır.
        var kind = initiatedBy == ForecastInitiators.PreMatch ? ForecastRequestKind.Refresh : ForecastRequestKind.Generated;
        await SaveAsync(result, ForecastRequestInfo.New(initiatedBy, kind));

        return result;
    }

    /*
     * Okuma anında eklenenler (önbelleğe yazılmaz):
     * - Resmi 11: tahmin üretildiğinde açıklanmamışsa ve maça PreMatchMinutes kaldıysa API'den (5 dk önbellekle) sorulur.
     * - PreMatchRefreshAt: maç öncesi yenileme açıksa (preMatchScheduled) ve zamanı gelmediyse planlanan zaman.
     * - Güncel maç durumu: başlama saati geçmiş ve kayıtta bitmemiş görünen maçta skor / durum / İY fikstürden (önbellekli) alınır; bağlantıyla açılan, listede olmayan bitmiş maçın başlığında saat yerine skor görünsün diye.
     * - Oyuncu puanları: kadrodaki oyuncuların sezon ortalaması (LineupRatings).
     * - Form: API-Football'un oynanmış maçlarından maç anına göre yeniden hesaplanır (RecentForm); önbellekteki form üretim anının kopyasıdır, maç bittikten sonra bu maçın sonucunu da içermesi için okumada güncellenir.
     */
    public async Task<ForecastResult> WithLiveDetailsAsync(ForecastResult result, bool preMatchScheduled, CancellationToken cancellationToken)
    {
        var now = _clock.GetLocalNow();
        if (now > result.Match.Kickoff && !MatchStatus.IsFinished(result.Match.Status))
        {
            try
            {
                if (await odds.GetMatchAsync(result.Match.Id, cancellationToken) is { } current)
                    result = result with { Match = current };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Current status for fixture {FixtureId} could not be loaded.", result.Match.Id);
            }
        }

        // Kayıtta resmi 11 yoksa ya da canlı / bitmiş maçta yedekleri eksikse (yedekler ayrıştırılmadan önce kaydedilmiş) güncel resmi kadro alınır.
        var started = MatchStatus.IsLive(result.Match.Status) || MatchStatus.IsFinished(result.Match.Status);
        if (result.Lineups is not { Count: > 0 } || (started && result.Lineups.Any(l => l.Kind == TeamLineup.Official && l.Substitutes is null)))
        {
            var lineups = await GetOfficialLineupsAsync(result.Match, now, cancellationToken);
            if (lineups.Count > 0)
                result = result with { Lineups = lineups, LineupsAfterForecast = result.Lineups is not { Count: > 0 } };
        }

        var opt = forecastOptions.Value;
        var refreshAt = result.Match.Kickoff.AddMinutes(-Math.Max(1, opt.PreMatchMinutes));
        if (preMatchScheduled && opt.PreMatchRefresh && now < refreshAt && result.GeneratedAt < refreshAt
            && !MatchStatus.IsFinished(result.Match.Status) && !MatchStatus.IsLive(result.Match.Status))
            result = result with { PreMatchRefreshAt = refreshAt };

        if (result.Absences is not null)
            result = result with { Absences = WithRotation(result.Match, await WithRecentFormAsync(result.Match, OfficialSquad.Reconcile(result.Absences, result.Lineups), cancellationToken), result.Lineups) };

        // Yayıncı kanalı: yayıncının kendi sayfası (BroadcastPages: Türkiye Kupası, beIN SPORTS ligleri) araştırmadan önce gelir; ad tek biçimde yazılır ("tabii spor" => "Tabii Spor"; eski kayıtlar da okunurken düzelir). Testlerde sayfalar yoksa yalnızca araştırma.
        // Birden fazla kanal virgülle yazılır ("TRT Spor, beIN SPORTS MAX 1"); numaralı kanalın yanındaki numarasız marka ("beIN SPORTS") atılır, tek başına ise kalır.
        var channel = broadcastPages is null ? null : (await broadcastPages.GetAsync(cancellationToken)).GetValueOrDefault(result.Match.Id);

        if (result.Absences is not null)
            result = result with
            {
                Absences = result.Absences with
                {
                    Broadcast = BroadcastPages.WithDefault(result.Match,
                        channel is not null ? GeminiAbsenceResearcher.BroadcasterName(channel) : GeminiAbsenceResearcher.Precise(result.Absences.Broadcast))
                }
            };

        // Hakem tahminden sonra atandıysa ya da değiştiyse TFF'nin sayfasındaki geçerlidir.
        if (result.Absences is not null)
            result = result with { Absences = RefereePages.WithOfficials(result.Absences, await OfficialsAsync(result.Match, cancellationToken)) };

        // Skor haberleri çoğunlukla gece analizinden sonra yayımlanır; okunurken eklenir.
        if (result.Insights is not null && scoreNews is not null)
            result = result with { Insights = result.Insights with { AiScores = ScoreNews.Merge(result.Insights.AiScores, await scoreNews.FindAsync(result.Match)) } };

        return await WithRefereePhotoAsync(await WithLineupRatingsAsync(result, cancellationToken), cancellationToken);
    }

    // Oyuncuların sezon ortalama puanı resmi ve muhtemel kadroya eklenir; istatistik 12 saat önbelleklidir, form satırıyla aynı kayıttan okunur.
    private async Task<ForecastResult> WithLineupRatingsAsync(ForecastResult result, CancellationToken cancellationToken)
    {
        if (result.Lineups is not { Count: > 0 } && result.Absences?.Lineups is not { Count: > 0 })
            return result;

        var match = result.Match;
        var homeTask = PlayerStatsAsync(match.HomeTeamId, match, cancellationToken);
        var awayTask = PlayerStatsAsync(match.AwayTeamId, match, cancellationToken);
        var (home, away) = (await homeTask, await awayTask);

        IReadOnlyList<TeamLineup>? Rated(IReadOnlyList<TeamLineup>? lineups) =>
            LineupRatings.Apply(LineupRatings.Apply(lineups, match.HomeTeam, home), match.AwayTeam, away);

        return result with
        {
            Lineups = Rated(result.Lineups),
            Absences = result.Absences is null ? null : result.Absences with { Lineups = Rated(result.Absences.Lineups) }
        };
    }

    private async Task<RefereePages.Officials?> OfficialsAsync(MatchSummary match, CancellationToken cancellationToken) =>
        refereePages is null ? null : await FailOpenAsync(() => refereePages.FindAsync(match, cancellationToken), "referee page", match.Id);

    // Resmi 11 maça PreMatchMinutes kala sorulur (öncesinde açıklanmaz); bitmiş maçta her zaman (uzun önbellekli kayıttan, ilk 11 ve yedeklerle). Bitmemiş maçta başlama saatinden 3 saat sonrası sorulmaz.
    private async Task<IReadOnlyList<TeamLineup>> GetOfficialLineupsAsync(MatchSummary match, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var finished = MatchStatus.IsFinished(match.Status);
        var untilKickoff = match.Kickoff - now;
        if (!finished && (untilKickoff > TimeSpan.FromMinutes(Math.Max(1, forecastOptions.Value.PreMatchMinutes)) || untilKickoff < TimeSpan.FromHours(-3)))
            return [];

        try
        {
            var lineups = (finished
                ? await odds.GetFinishedLineupsAsync(match.Id, cancellationToken)
                : await odds.GetLineupsAsync(match.Id, cancellationToken)) ?? [];

            return lineupPages is null ? lineups : await lineupPages.CompleteAsync(match, lineups, odds, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Lineups for fixture {FixtureId} could not be loaded.", match.Id);

            return [];
        }
    }

    /*
     * Önbellekteki tahmin, teknik direktör adı açılmadan (CoachName, "O. Buruk" => "Okan Buruk") önce üretilmiş olabilir.
     * Adlardan biri hâlâ kısaltmaysa gösterilirken yeniden okunur; tahmin yeniden üretilmez, AI çağrılmaz. Adlar coach:v3 önbelleğinden gelir (API isteği takım başına önbellek süresinde bir kez). Önbellekteki kayıt değiştirilmez; süresi dolup tahmin yeniden üretilince tam ad zaten içinde olur.
     */
    private async Task<ForecastResult> WithFullCoachNamesAsync(ForecastResult cached, CancellationToken cancellationToken)
    {
        if (cached.Coaches is not { } coaches || !(IsAbbreviated(coaches.Home) || IsAbbreviated(coaches.Away)))
            return cached;

        var fresh = await GetCoachesAsync(cached.Match, cached.Lineups, cancellationToken);

        return fresh is null ? cached : cached with { Coaches = new MatchCoaches(fresh.Home ?? coaches.Home, fresh.Away ?? coaches.Away) };
    }

    // Önbellekteki tahmin kadro değerleri dosyası güncellenmeden önce üretilmiş olabilir: gösterilirken dosyadan uygulanır.
    private static ForecastResult WithSquadValues(ForecastResult cached) =>
        cached with { Absences = SquadValues.Apply(cached.Match, cached.Absences) };

    // "O. Buruk" biçimi: harf + nokta + boşluk ile başlayan ad.
    public static bool IsAbbreviated(string? name) =>
        name is { Length: > 3 } && char.IsLetter(name[0]) && name[1] == '.' && name[2] == ' ';

    /*
     * İki takımın teknik direktörü, sırayla:
     * 1. Bu maçın resmi 11'i (fixtures/lineups: maça özel).
     * 2. Türkiye liglerinde lig sayfası (CoachPages): güncel hoca; görev boşsa ad da boş kalır.
     * 3. Takımın son oynadığı maçın resmi 11'i: hoca değişikliğini ilk maçta yansıtır. Kayıt son maçtan sonra bir değişiklik gösteriyorsa (hoca ayrıldı / yeni hoca başladı) kayıttaki geçerlidir (UnlessReplacedAsync). API-Football'un teknik direktör kaydı haftalarca eski kalabiliyor (ör. Fenerbahçe'de ayrılan geçici hoca hâlâ "şu anki" görünüyordu). Son maç listesi ve bitmiş maçın kadrosu zaten önbellekte (form için de kullanılıyor); ek istek takım başına en fazla bir kez.
     * 4. API-Football'un teknik direktör kaydı (coachs, önbellek 1 gün).
     * Resmi 11'deki ad kısaltmaysa ("A. Schreuder") ve lig sayfasındaki ya da kayıttaki tam ad aynı soyadla bitiyorsa tam ad kullanılır; bitmiyorsa (kayıt eski hocayı gösteriyor) kısaltma kalır. Takım id'si yoksa ya da hiçbiri bulunamazsa null.
     * MatchesController.GetCoaches da kullanır.
     */
    public async Task<MatchCoaches?> GetCoachesAsync(MatchSummary match, IReadOnlyList<TeamLineup>? lineups, CancellationToken cancellationToken)
    {
        var fromLineups = CoachLineups.FromLineups(match, lineups);
        async Task<string?> Coach(int? teamId)
        {
            if (teamId is null)
                return null;

            try
            {
                return await odds.GetCoachAsync(teamId.Value, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Coach of team {TeamId} could not be loaded.", teamId);

                return null;
            }
        }

        async Task<string?> LastMatchCoach(int? teamId, string team)
        {
            if (teamId is null)
                return null;

            try
            {
                var last = (await odds.GetRecentMatchesAsync(teamId.Value, cancellationToken))
                    .FirstOrDefault(m => m.FixtureId > 0 && m.FixtureId != match.Id && m.Kickoff < match.Kickoff);

                if (last is null)
                    return null;

                var coach = CoachLineups.ForTeam(await odds.GetLineupsAsync(last.FixtureId, cancellationToken), team);

                return coach is null ? null : await UnlessReplacedAsync(coach, teamId.Value, last.Kickoff, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Coach of team {TeamId} from its last match could not be loaded.", teamId);

                return null;
            }
        }

        async Task<string?> Resolve(string? lineupCoach, int? teamId, string team)
        {
            var page = await PageCoachAsync(match, team, cancellationToken);
            if (page is not null && (lineupCoach is null || (IsAbbreviated(lineupCoach) && CoachPages.SameSurname(lineupCoach, page.Coach))))
                return page.Coach;

            var coach = lineupCoach ?? await LastMatchCoach(teamId, team);

            return coach is not null && !IsAbbreviated(coach) ? coach : CoachLineups.Prefer(coach, await Coach(teamId));
        }

        var homeTask = Resolve(fromLineups.Home, match.HomeTeamId, match.HomeTeam);
        var awayTask = Resolve(fromLineups.Away, match.AwayTeamId, match.AwayTeam);
        var (home, away) = (await homeTask, await awayTask);

        return home is null && away is null ? null : new MatchCoaches(home, away);
    }

    /*
     * Son maçın resmi 11'indeki hoca, teknik direktör kaydı o maçtan sonraki bir değişikliği gösteriyorsa kullanılmaz (ör. Feyenoord: hoca son maçından sonra istifa etti, sıradaki maçta eski hoca görünüyordu):
     * - Kayıttaki şu anki hoca başka biri ve görevi son maç günü ya da sonrasında başlamışsa (yeni / geçici hoca) => kayıttaki hoca.
     * - Son maçın hocası kayıtta bu takımdan ayrılmış görünüyorsa => kayıttaki şu anki hoca; o da yoksa null (eski hoca gösterilmez, prompt'a da girmez).
     * Kayıt alınamazsa ya da önbellekteki eski biçimde değişiklik bilgisi yoksa son maçın hocası kalır (fail-open).
     */
    private async Task<string?> UnlessReplacedAsync(string lastCoach, int teamId, DateTimeOffset lastKickoff, CancellationToken cancellationToken)
    {
        TeamCoachRecord? record;
        try
        {
            record = await odds.GetCoachRecordAsync(teamId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Coach record of team {TeamId} could not be loaded; keeping the coach of its last match.", teamId);

            return lastCoach;
        }

        if (record is null)
            return lastCoach;

        var current = record.Current;
        var replaced = current is not null && !CoachLineups.SamePerson(current, lastCoach);
        if (replaced && record.CurrentSince is { } since && since >= IstanbulTime.LocalDate(lastKickoff))
            return current;

        if (record.Former.Any(f => CoachLineups.SamePerson(f, lastCoach)) && (current is null || replaced))
            return current;

        return lastCoach;
    }

    // Fail-open: oran alınamazsa (kota, ağ, sağlayıcı hatası) karşılaştırma olmadan devam edilir.
    private async Task<MarketOdds?> GetMarketOddsAsync(int fixtureId, CancellationToken cancellationToken)
    {
        if (!forecastOptions.Value.MarketComparison)
            return null;

        try
        {
            return await odds.GetMarketOddsAsync(fixtureId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Market odds for fixture {FixtureId} could not be loaded; forecasting without market comparison.", fixtureId);

            return null;
        }
    }

    // Fail-open: araştırma hata verirse (veya null dönerse) tahmin yine üretilir; prompt'ta "bilgi alınamadı" yazar.
    private async Task<AbsenceReport> GetAbsencesAsync(MatchSummary match, CancellationToken cancellationToken)
    {
        try
        {
            return await absenceResearcher.GetAsync(match, cancellationToken) ?? AbsenceReport.UnavailableReport();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Absences for fixture {FixtureId} could not be loaded; forecasting without them.", match.Id);

            return AbsenceReport.UnavailableReport();
        }
    }

    /*
     * Tahmin önbellek süresi (Ai:CacheMinutes) eksik oyuncu durumuna göre kısalır:
     * - Pending (maç günü değil): en geç maç gününün başında (00:00) biter; maç günü tahmin eksiklerle yeniden üretilir.
     * - Preliminary (ön bilgi): ayrıca ön bilginin yenilenme aralığını (Absences:PreliminaryCacheHours) aşmaz; yenilenen eksik listesiyle tahmin de güncellenir. Maç günü kesinleşen eksiklerle yeniden üretilir.
     * - Ready (maç günü): Absences:CacheMinutes'ı aşmaz; kadro bilgisi maça yaklaştıkça netleştiği için tahmin de tazelenir.
     */
    public TimeSpan ForecastCacheTtl(MatchSummary match, AbsenceReport absences, DateTime now)
    {
        var ttl = TimeSpan.FromMinutes(aiOptions.Value.CacheMinutes);
        if (absences.State == AbsenceReport.Pending)
        {
            var untilMatchDay = match.Kickoff.ToLocalTime().Date - now;
            ttl = untilMatchDay < ttl ? untilMatchDay : ttl;
        }
        else if (absences.State == AbsenceReport.Preliminary)
        {
            var refresh = GeminiAbsenceResearcher.PreliminaryTtl(match.Kickoff.ToLocalTime().Date - now, absenceOptions.Value);
            ttl = refresh < ttl ? refresh : ttl;
        }
        else if (absences.State == AbsenceReport.Ready)
        {
            var refresh = TimeSpan.FromMinutes(absenceOptions.Value.CacheMinutes);
            ttl = refresh < ttl ? refresh : ttl;
        }

        return ttl < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : ttl;
    }

    /*
     * AI çağrısı ölçülür ve başarılı/başarısız her çağrı ai_usages'a yazılır (admin maliyet raporu).
     * İstemci iptali (OperationCanceledException) sağlayıcı hatası değildir, kaydedilmez.
     */
    private Task<AiCompletion> CallAiAsync(int fixtureId, string userPrompt, CancellationToken cancellationToken) =>
        CallAiAsync(fixtureId, ForecastPrompt.System, userPrompt, AiUsagePurpose.Forecast, cancellationToken);

    private async Task<AiCompletion> CallAiAsync(int fixtureId, string systemPrompt, string userPrompt, string purpose, CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var completion = await ai.CompleteAsync(systemPrompt, userPrompt, cancellationToken);
            await RecordUsageAsync(fixtureId, purpose, completion, null, started);

            return completion;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Sağlayıcının gerçek kodu (ör. 429) kaydedilir; istemciye dönen kod farklı olabilir (429 => 503).
            var fe = ex as ForecastException;
            await RecordUsageAsync(fixtureId, purpose, null, fe?.UpstreamStatusCode ?? fe?.StatusCode, started);
            throw;
        }
    }

    // Fail-open: kullanım kaydı yazılamazsa tahmin akışı etkilenmez. CancellationToken.None: istemci kapansa da kayıt yazılsın.
    private async Task RecordUsageAsync(int fixtureId, string purpose, AiCompletion? completion, int? failedStatusCode, long started)
    {
        try
        {
            var duration = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            if (purpose == AiUsagePurpose.Forecast)
                await usageStore.RecordAsync(fixtureId, completion, failedStatusCode, duration, CancellationToken.None);
            else
                await usageStore.RecordPurposeAsync(fixtureId, purpose, completion, failedStatusCode, duration, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "AI usage for fixture {FixtureId} could not be recorded.", fixtureId);
        }
    }

    /*
     * Kalıcı kayıt fail-open: veritabanı hatası kullanıcıya tahmin dönülmesini engellemez (Redis gibi).
     * CancellationToken.None: istemci bağlantıyı kapatsa da AI'a ödenen tahmin kaydedilsin.
     */
    // Tahmin ve işlem kaydı (forecast_requests) birlikte; hata tahmini döndürmeyi engellemez (fail-open, loglanır).
    private async Task SaveAsync(ForecastResult result, ForecastRequestInfo request)
    {
        try
        {
            await store.SaveAsync(result, request, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Forecast for fixture {FixtureId} could not be saved to the database.", result.Match.Id);
        }
        // Ana sayfa özeti yeni olasılıklarla yeniden oluşsun (MatchesController.GetFeatured).
        try
        {
            await cache.RemoveAsync(CacheKeys.FeaturedOutcome(result.Match.Id));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Featured outcome cache of fixture {FixtureId} could not be removed.", result.Match.Id);
        }
    }

    private AiStatsResponse Parse(string raw)
    {
        // Model kurala uymayıp ```json bloğu veya ön metin eklerse ilk { ... son } aralığını al.
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            logger.LogWarning("AI response does not contain valid JSON bounds. Raw: {Raw}", raw);
            throw new ForecastException(Lang.T("Yapay zeka cevabı JSON içermiyor.", "The AI response does not contain JSON."));
        }

        try
        {
            return JsonSerializer.Deserialize<AiStatsResponse>(raw[start..(end + 1)], JsonOpts)
                   ?? throw new JsonException("empty");
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "AI JSON parse failed. Raw: {Raw}", raw);
            throw new ForecastException(Lang.T("Yapay zeka cevabı okunamadı, tekrar deneyin.", "The AI response could not be read, please try again."));
        }
    }
}
using MatchForecast.Api.Services.Weather;
using System.Text.Json;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using MatchForecast.Api.Options;
using Microsoft.Extensions.Options;
using MatchForecast.Api.Services.Redis;
using MatchForecast.Api.Services.ApiFootball;
using MatchForecast.Api.Services.Absences;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Tahmin akışı:
 * 1. Maç bilgisi (API-Football, cache'li).
 * 2. Model, metriklerin beklenen değerlerini JSON olarak verir.
 * 3. ProjectionBuilder değerleri doğrular, Poisson ile aralık ve olasılıkları hesaplar.
 * 4. PredictionSelector katalogdan tahmin listesini seçer.
 * 5. Piyasa karşılaştırması (MarketBlender): maç öncesi oranlar alınır, model ile karşılaştırılır. Yalnızca gösterilir
 *    (forecast.market yetkisi); tahmin seçimini değiştirmez. Oran alınamazsa tahmin yine üretilir.
 * 6. Sonuç Redis'e (okuma için) ve veritabanına (kalıcı kayıt, IForecastStore) yazılır.
 * Ek bilgiler (hepsi fail-open, alınamazsa tahmin yine üretilir): teknik direktörler (API-Football /coachs, takım başına haftalık önbellek) ve maça PreMatchMinutes kala açıklandıysa resmi ilk 11'ler (prompt'a da girer).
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
    IWeatherProvider? weather = null)
{
    /*
     * Aynı maç için eşzamanlı cache miss'lerde AI bir kez çağrılsın (ör. ön ısıtma çalışırken kullanıcı aynı maça tıklarsa).
     * Sabit sayıda kilit (maç id'sine göre) kullanılır, maç başına nesne birikmez. Tek instance içinde geçerlidir.
     */
    private static readonly SemaphoreSlim[] FixtureLocks =
        Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString
    };

    public async Task<IReadOnlyList<ForecastResult>> GetPopularForecastsAsync(DateOnly date, int count, bool refresh, CancellationToken ct,
        string? initiatedBy = null)
    {
        var popularMatches = await odds.GetPopularMatchesAsync(date, count, ct);
        var results = new List<ForecastResult>();

        foreach (var match in popularMatches)
        {
            try
            {
                var forecast = await GetForecastAsync(match.Id, refresh, ct, initiatedBy);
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
    public static string CacheKey(int fixtureId) => $"forecast:v6:{fixtureId}";

    /// <param name="initiatedBy">
    /// İşlem kaydına (forecast_requests) yazılan başlatan: kullanıcı adı ya da iş adı (ForecastInitiators). Yalnızca tahmin
    /// üretilirse kullanılır; önbellekten dönen cevap işlem sayılmaz.
    /// </param>
    public async Task<ForecastResult> GetForecastAsync(int fixtureId, bool refresh, CancellationToken ct, string? initiatedBy = null)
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
            var cached = await cache.GetAsync<ForecastResult>(key);
            if (cached is not null)
                return await ViewedAsync(cached, initiatedBy);
        }

        var gate = FixtureLocks[(fixtureId & int.MaxValue) % FixtureLocks.Length];
        await gate.WaitAsync(ct);
        try
        {
            // Kilit beklenirken başka bir istek (ör. ön ısıtma) aynı tahmini üretip cache'e yazmış olabilir.
            if (!refresh)
            {
                var cached = await cache.GetAsync<ForecastResult>(key);
                if (cached is not null)
                    return await ViewedAsync(cached, initiatedBy);
            }

            return await GenerateAsync(fixtureId, key, ct, initiatedBy);
        }
        finally
        {
            gate.Release();
        }
    }

    /*
     * Önbellekten verilen hazır tahmin, kullanıcı ya da misafir istediyse görüntüleme olarak kaydedilir (forecast_requests,
     * Kind = View). İşlerin (gece, maç öncesi, ön ısıtma) okumaları kaydedilmez. Kayıt hatası cevabı engellemez (fail-open).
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

    private async Task<ForecastResult> GenerateAsync(int fixtureId, string key, CancellationToken ct, string? initiatedBy)
    {
        var match = await odds.GetMatchAsync(fixtureId, ct);
        if (match is null)
        {
            logger.LogWarning("Fixture {FixtureId} not found.", fixtureId);
            throw new ForecastException(Lang.T("Maç bulunamadı.", "Match not found."), StatusCodes.Status404NotFound);
        }

        var absences = await GetAbsencesAsync(match, ct);
        var lineups = await GetOfficialLineupsAsync(match, DateTimeOffset.Now, ct);
        // Başlama saatindeki hava (stat şehri); alınamazsa null, tahmin havasız üretilir.
        var conditions = weather is null ? null : await weather.GetAsync(match, ct);
        var raw = (await CallAiAsync(fixtureId, ForecastPrompt.BuildUser(match, absences, lineups, conditions), ct)).Text;
        var response = Parse(raw);

        var opt = forecastOptions.Value;
        var projection = ProjectionBuilder.Build(response, opt, logger);
        var predictions = PredictionSelector.Select(projection, opt);

        if (predictions.Count == 0)
        {
            logger.LogWarning("No predictions could be selected for fixture {Id}. Raw: {Raw}", fixtureId, raw);
            throw new ForecastException(Lang.T("Yapay zeka geçerli bir tahmin üretmedi, tekrar deneyin.", "The AI did not produce a valid forecast, please try again."));
        }

        var market = MarketBlender.Compare(projection, await GetMarketOddsAsync(fixtureId, ct), opt.MarketWeight);
        var result = new ForecastResult(match, LocalizedText.Of(response.Summary, response.SummaryEn), projection.Outcomes, projection.Stats,
            predictions, DateTimeOffset.Now, absences, market, await GetCoachesAsync(match, ct), lineups.Count > 0 ? lineups : null,
            Weather: conditions);
        await cache.SetAsync(key, result, ForecastCacheTtl(match, absences, DateTime.Now));
        await SaveAsync(result, ForecastRequestInfo.New(initiatedBy));
        return result;
    }

    /*
     * Okuma anında eklenenler (önbelleğe yazılmaz):
     * - Resmi 11: tahmin üretildiğinde açıklanmamışsa ve maça PreMatchMinutes kaldıysa API'den (5 dk önbellekle) sorulur.
     * - PreMatchRefreshAt: maç öncesi yenileme açıksa (preMatchScheduled) ve zamanı gelmediyse planlanan zaman.
     * - Güncel maç durumu: başlama saati geçmiş ve kayıtta bitmemiş görünen maçta skor / durum / İY fikstürden (önbellekli) alınır; bağlantıyla açılan, listede olmayan bitmiş maçın başlığında saat yerine skor görünsün diye.
     */
    public async Task<ForecastResult> WithLiveDetailsAsync(ForecastResult result, bool preMatchScheduled, CancellationToken ct)
    {
        var now = DateTimeOffset.Now;
        if (now > result.Match.Kickoff && !MatchStatus.IsFinished(result.Match.Status))
        {
            try
            {
                if (await odds.GetMatchAsync(result.Match.Id, ct) is { } current)
                    result = result with { Match = current };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Current status for fixture {FixtureId} could not be loaded.", result.Match.Id);
            }
        }

        if (result.Lineups is not { Count: > 0 })
        {
            var lineups = await GetOfficialLineupsAsync(result.Match, now, ct);
            if (lineups.Count > 0)
                result = result with { Lineups = lineups };
        }

        var opt = forecastOptions.Value;
        var refreshAt = result.Match.Kickoff.AddMinutes(-Math.Max(1, opt.PreMatchMinutes));
        if (preMatchScheduled && opt.PreMatchRefresh && now < refreshAt && result.GeneratedAt < refreshAt
            && !MatchStatus.IsFinished(result.Match.Status) && !MatchStatus.IsLive(result.Match.Status))
            result = result with { PreMatchRefreshAt = refreshAt };
        return result;
    }

    // Resmi 11 yalnızca maça PreMatchMinutes kala ve maçtan en fazla 3 saat sonrasına kadar sorulur (öncesinde açıklanmaz).
    private async Task<IReadOnlyList<TeamLineup>> GetOfficialLineupsAsync(MatchSummary match, DateTimeOffset now, CancellationToken ct)
    {
        var untilKickoff = match.Kickoff - now;
        if (untilKickoff > TimeSpan.FromMinutes(Math.Max(1, forecastOptions.Value.PreMatchMinutes)) || untilKickoff < TimeSpan.FromHours(-3))
            return [];
        try
        {
            return await odds.GetLineupsAsync(match.Id, ct) ?? [];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Lineups for fixture {FixtureId} could not be loaded.", match.Id);
            return [];
        }
    }

    // Takım id'si yoksa (eski önbellek, başka sağlayıcı) veya ikisi de bulunamazsa null.
    private async Task<MatchCoaches?> GetCoachesAsync(MatchSummary match, CancellationToken ct)
    {
        async Task<string?> Coach(int? teamId)
        {
            if (teamId is null)
                return null;
            try
            {
                return await odds.GetCoachAsync(teamId.Value, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Coach of team {TeamId} could not be loaded.", teamId);
                return null;
            }
        }

        var home = await Coach(match.HomeTeamId);
        var away = await Coach(match.AwayTeamId);
        return home is null && away is null ? null : new MatchCoaches(home, away);
    }

    // Fail-open: oran alınamazsa (kota, ağ, sağlayıcı hatası) karşılaştırma olmadan devam edilir.
    private async Task<MarketOdds?> GetMarketOddsAsync(int fixtureId, CancellationToken ct)
    {
        if (!forecastOptions.Value.MarketComparison)
            return null;
        try
        {
            return await odds.GetMarketOddsAsync(fixtureId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Market odds for fixture {FixtureId} could not be loaded; forecasting without market comparison.", fixtureId);
            return null;
        }
    }

    // Fail-open: araştırma hata verirse (veya null dönerse) tahmin yine üretilir; prompt'ta "bilgi alınamadı" yazar.
    private async Task<AbsenceReport> GetAbsencesAsync(MatchSummary match, CancellationToken ct)
    {
        try
        {
            return await absenceResearcher.GetAsync(match, ct) ?? AbsenceReport.UnavailableReport();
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
     * - Preliminary (ön bilgi): ayrıca ön bilginin yenilenme aralığını (Absences:PreliminaryCacheHours) aşmaz; yenilenen
     *   eksik listesiyle tahmin de güncellenir. Maç günü kesinleşen eksiklerle yeniden üretilir.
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
    private async Task<AiCompletion> CallAiAsync(int fixtureId, string userPrompt, CancellationToken ct)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var completion = await ai.CompleteAsync(ForecastPrompt.System, userPrompt, ct);
            await RecordUsageAsync(fixtureId, completion, null, started);
            return completion;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Sağlayıcının gerçek kodu (ör. 429) kaydedilir; istemciye dönen kod farklı olabilir (429 → 503).
            var fe = ex as ForecastException;
            await RecordUsageAsync(fixtureId, null, fe?.UpstreamStatusCode ?? fe?.StatusCode, started);
            throw;
        }
    }

    // Fail-open: kullanım kaydı yazılamazsa tahmin akışı etkilenmez. CancellationToken.None: istemci kapansa da kayıt yazılsın.
    private async Task RecordUsageAsync(int fixtureId, AiCompletion? completion, int? failedStatusCode, long started)
    {
        try
        {
            await usageStore.RecordAsync(fixtureId, completion, failedStatusCode,
                System.Diagnostics.Stopwatch.GetElapsedTime(started), CancellationToken.None);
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
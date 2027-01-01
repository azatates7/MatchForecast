using MatchForecast.Common.Enums;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Api.Services.Locks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.AI;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Persistence;

namespace MatchForecast.Tests;

public class ForecastServiceTests
{
    private const string ValidAiJson = """
        {
          "summary": "Ev sahibi önde.",
          "homeGoals": { "expected": 1.6, "reasoning": "Ev sahibi içeride etkili." },
          "awayGoals": { "expected": 1.0, "reasoning": "Deplasman hücumu zayıf." },
          "firstHalfGoals": { "expected": 1.1, "reasoning": "İlk yarı temkinli." },
          "corners": { "expected": 10.2, "reasoning": "Kanat oyunu." },
          "yellowCards": { "expected": 4.6, "reasoning": "Sert maç." },
          "redCards": { "expected": 0.2, "reasoning": "Lig ortalaması." }
        }
        """;

    private readonly Mock<IOddsProvider> _mockOdds = new();
    private readonly Mock<IForecastAiClient> _mockAi = new();
    private readonly IRedisCacheService _cache = new InMemoryRedisCacheService();
    private readonly Mock<IForecastStore> _mockStore = new();
    private readonly Mock<IAiUsageStore> _mockUsage = new();
    private readonly Mock<IAbsenceResearcher> _mockAbsences = new();

    private ForecastService CreateService(int dailyCallLimit = 0, ScoreNews? scoreNews = null) => new(
        _mockOdds.Object,
        _mockAi.Object,
        _cache,
        _mockStore.Object,
        _mockUsage.Object,
        _mockAbsences.Object,
        Options.Create(new AiOptions { CacheMinutes = 30, DailyCallLimit = dailyCallLimit }),
        Options.Create(new AbsencesOptions { CacheMinutes = 240 }),
        Options.Create(new ForecastOptions { PredictionCount = 5 }),
        NullLogger<ForecastService>.Instance,
        scoreNews: scoreNews);

    private void SetupMatch(int id = 1) =>
        _mockOdds.Setup(o => o.GetMatchAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchSummary(id, DateTimeOffset.Now, "Serie A", "Italy", "Inter", "Milan", "NS"));

    private void SetupAi(string response) =>
        _mockAi.Setup(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiCompletion(response));

    // Günlük AI çağrı sınırı (Ai:DailyCallLimit) dolunca yeni analiz üretilmez: 429 döner, AI çağrılmaz.
    [Fact]
    public async Task GetForecastAsync_DailyCallLimitReached_ThrowsWithoutCallingAi()
    {
        const int id = 9203;
        SetupMatch(id);
        SetupAi(ValidAiJson);
        _mockUsage.Setup(u => u.CallsTodayAsync(It.IsAny<CancellationToken>())).ReturnsAsync(200);

        var ex = await Assert.ThrowsAsync<ForecastException>(() =>
            CreateService(dailyCallLimit: 200).GetForecastAsync(id, false, CancellationToken.None));

        Assert.Equal(429, ex.StatusCode);
        _mockAi.Verify(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // Admin'in "Yeniden analiz et"i (refresh + freshInputs) günlük sınırdan etkilenmez.
    [Fact]
    public async Task GetForecastAsync_DailyCallLimitReached_AdminReanalysisStillRuns()
    {
        const int id = 9204;
        SetupMatch(id);
        SetupAi(ValidAiJson);
        _mockUsage.Setup(u => u.CallsTodayAsync(It.IsAny<CancellationToken>())).ReturnsAsync(200);

        await CreateService(dailyCallLimit: 200).GetForecastAsync(id, true, CancellationToken.None, freshInputs: true);

        _mockAi.Verify(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // Maç öncesi yenileme: AI hatasında ya da günlük sınır doluyken maç "yenilendi" işaretli kalmaz, sonraki tarama yeniden dener; başarılı maç bir daha yenilenmez.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreMatchRefresh_RetriesTheMatchOnTheNextScan_UntilItSucceeds(bool dailyLimit)
    {
        const int id = 9205;
        var kickoff = DateTimeOffset.Now.AddMinutes(30);
        _mockOdds.Setup(o => o.GetMatchAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchSummary(id, kickoff, "Türkiye Kupası", "Turkey", "Gaziantep FK", "Balıkesirspor", "NS"));
        _mockOdds.Setup(o => o.GetLineupsAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new TeamLineup("Gaziantep FK", null, [], TeamLineup.Official), new TeamLineup("Balıkesirspor", null, [], TeamLineup.Official)]);
        if (dailyLimit)
            _mockUsage.Setup(u => u.CallsTodayAsync(It.IsAny<CancellationToken>())).ReturnsAsync(200);
        else
            SetupAi("bozuk cevap");

        await using var services = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase($"pre-match-{dailyLimit}"))
            .AddScoped(_ => CreateService(dailyCallLimit: 200))
            .BuildServiceProvider();
        var db = services.GetRequiredService<AppDbContext>();
        db.Forecasts.Add(new ForecastRecord { FixtureId = id, Kickoff = TimeZoneInfo.ConvertTime(kickoff, IstanbulTime.Zone).DateTime });
        await db.SaveChangesAsync();
        var job = new PreMatchRefreshJob(db, _mockOdds.Object, new DistributedLock(_cache, scopes: null), services.GetRequiredService<IServiceScopeFactory>(),
            new JobRunStore(db, NullLogger<JobRunStore>.Instance), Options.Create(new ForecastOptions()), NullLogger<PreMatchRefreshJob>.Instance, TimeProvider.System);

        await job.RunAsync(CancellationToken.None);
        Assert.False(await _cache.ExistsAsync(PreMatchRefreshJob.DoneKey(id)));

        _mockUsage.Setup(u => u.CallsTodayAsync(It.IsAny<CancellationToken>())).ReturnsAsync(0);
        SetupAi(ValidAiJson);
        _mockAi.Invocations.Clear();
        await job.RunAsync(CancellationToken.None);
        await job.RunAsync(CancellationToken.None);

        Assert.True(await _cache.ExistsAsync(PreMatchRefreshJob.DoneKey(id)));
        _mockAi.Verify(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // "Yeniden analiz et" (refresh + freshInputs): maçın önbellekteki girdileri (eksik oyuncu raporu, kadro, oranlar) silinir, tahmin yeniden toplanan verilerle üretilir.
    [Fact]
    public async Task GetForecastAsync_RefreshWithFreshInputs_ClearsCachedMatchInputs()
    {
        const int id = 9201;
        SetupMatch(id);
        SetupAi(ValidAiJson);
        await _cache.SetAsync(CacheKeys.AbsencesMatchDay(id), "eski", TimeSpan.FromMinutes(5));
        await _cache.SetAsync(CacheKeys.Lineups(id), "eski", TimeSpan.FromMinutes(5));

        await CreateService().GetForecastAsync(id, true, CancellationToken.None, freshInputs: true);

        Assert.False(await _cache.ExistsAsync(CacheKeys.AbsencesMatchDay(id)));
        Assert.False(await _cache.ExistsAsync(CacheKeys.Lineups(id)));
    }

    // Maç öncesi yenileme (refresh, freshInputs yok) yalnızca tahmini yeniler; önbellekteki girdilere dokunmaz.
    [Fact]
    public async Task GetForecastAsync_RefreshWithoutFreshInputs_KeepsCachedMatchInputs()
    {
        const int id = 9202;
        SetupMatch(id);
        SetupAi(ValidAiJson);
        await _cache.SetAsync(CacheKeys.Lineups(id), "eski", TimeSpan.FromMinutes(5));

        await CreateService().GetForecastAsync(id, true, CancellationToken.None);

        Assert.True(await _cache.ExistsAsync(CacheKeys.Lineups(id)));
    }

    // Maç kilidi başka bir API örneğindeyse (Redis kilidi) üretim beklenir; o örnek tahmini yazınca AI çağrılmadan okunur.
    [Fact]
    public async Task GetForecastAsync_WaitsForLockHeldByAnotherInstance_ThenReadsItsResult()
    {
        const int id = 9101;
        SetupMatch(id);
        SetupAi(ValidAiJson);
        // Diğer örneğin üreteceği sonuç: ayrı önbellekli bir servisle hazırlanır.
        var otherCache = new InMemoryRedisCacheService();
        var other = new ForecastService(_mockOdds.Object, _mockAi.Object, otherCache, _mockStore.Object, _mockUsage.Object,
            _mockAbsences.Object, Options.Create(new AiOptions { CacheMinutes = 30 }), Options.Create(new AbsencesOptions { CacheMinutes = 240 }),
            Options.Create(new ForecastOptions { PredictionCount = 5 }), NullLogger<ForecastService>.Instance);
        var produced = await other.GetForecastAsync(id, false, CancellationToken.None);
        _mockAi.Invocations.Clear();

        var held = await _cache.AcquireLockAsync(ForecastService.FixtureLockKey(id), TimeSpan.FromMinutes(5));
        Assert.True(held.Acquired);

        var pending = CreateService().GetForecastAsync(id, false, CancellationToken.None);
        await Task.Delay(300);
        Assert.False(pending.IsCompleted); // Kilit diğer örnekte: bekliyor

        await _cache.SetAsync(ForecastService.CacheKey(id), produced);
        await _cache.ReleaseLockAsync(ForecastService.FixtureLockKey(id), held.Token!);

        var result = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(produced.Summary.Tr, result.Summary.Tr);
        _mockAi.Verify(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // Üretim hata verse de Redis kilidi bırakılır; sonraki istek beklemeden dener.
    [Fact]
    public async Task GetForecastAsync_ReleasesFixtureLock_WhenGenerationFails()
    {
        const int id = 9102;
        SetupMatch(id);
        SetupAi("not json");

        await Assert.ThrowsAsync<ForecastException>(() => CreateService().GetForecastAsync(id, false, CancellationToken.None));

        Assert.False(await _cache.ExistsAsync(ForecastService.FixtureLockKey(id)));
    }

    // Lig maçları varsa beklenti sezon verisinden gelir: prompt'a yazılır, modelin değeri ona bağlanır, sürüm "+base" olur.
    [Fact]
    public async Task GetForecastAsync_UsesSeasonRatings_InPromptAndResult()
    {
        const int id = 9301;
        var kickoff = DateTimeOffset.Now.AddDays(1);
        _mockOdds.Setup(o => o.GetMatchAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchSummary(id, kickoff, "Serie A", "Italy", "Inter", "Milan", "NS", LeagueId: 135, Season: 2026, HomeTeamId: 1, AwayTeamId: 2,
                Round: "Regular Season - 17"));
        // Inter (1) her maçını 3-0 kazanır, Milan (2) her maçını 1-3 kaybeder.
        var fixtures = Enumerable.Range(1, 24).Select(i => i % 2 == 0
            ? new RefereeFixture(i, kickoff.AddDays(-i * 4), null, 1, "Inter", 3, "Roma", 3, 0)
            : new RefereeFixture(i, kickoff.AddDays(-i * 4), null, 4, "Lazio", 2, "Milan", 3, 1)).ToList();
        _mockOdds.Setup(o => o.GetSeasonFixturesAsync(135, 2026, It.IsAny<CancellationToken>())).ReturnsAsync(fixtures);
        SetupAi(ValidAiJson);
        var prompts = new List<string>();
        _mockAi.Setup(a => a.CompleteAsync(It.IsAny<string>(), Capture.In(prompts), It.IsAny<CancellationToken>())).ReturnsAsync(new AiCompletion(ValidAiJson));

        var result = await CreateService().GetForecastAsync(id, false, CancellationToken.None);

        Assert.Contains("Veriye dayalı gol beklentisi (son iki sezonun maçları", Assert.Single(prompts));
        Assert.True(result.Stats.Single(s => s.Metric == StatMetric.HomeGoals).Expected > 1.6m);
        Assert.Equal("v6+base", result.Version);
    }

    // Tarafsız sahadaki kupa finali: ortam prompt'a yazılır, turu geçme olasılığı eklenir.
    [Fact]
    public async Task GetForecastAsync_AddsQualification_AndNeutralVenue_ToCupFinal()
    {
        const int id = 9302;
        _mockOdds.Setup(o => o.GetMatchAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchSummary(id, DateTimeOffset.Now.AddDays(1), "Türkiye Kupası", "Turkey", "Galatasaray", "Fenerbahce", "NS", LeagueId: 206, Season: 2026,
                HomeTeamId: 645, AwayTeamId: 611, Round: "Final", VenueName: "Atatürk Olimpiyat Stadı", VenueCity: "Istanbul"));
        var prompts = new List<string>();
        _mockAi.Setup(a => a.CompleteAsync(It.IsAny<string>(), Capture.In(prompts), It.IsAny<CancellationToken>())).ReturnsAsync(new AiCompletion(ValidAiJson));

        var result = await CreateService().GetForecastAsync(id, false, CancellationToken.None);

        Assert.Contains("Tarafsız saha", Assert.Single(prompts));
        Assert.Contains("Derbi", prompts[0]);
        Assert.True(result.Outcomes.QualifyHome > result.Outcomes.Home);
        Assert.Equal(100, result.Outcomes.QualifyHome + result.Outcomes.QualifyAway);
    }

    // Championship'te kanal bulunamazsa okunurken S Sport Plus ve Sky Sports yazılır; tahmine kaydedilmez.
    [Theory]
    [InlineData(null, "S Sport Plus, Sky Sports")]
    [InlineData("Sky Sports", "S Sport Plus, Sky Sports")]
    [InlineData("S Sport", "S Sport")]
    public async Task WithLiveDetailsAsync_AddsDefaultChannelForChampionship(string? found, string expected)
    {
        _mockOdds.Setup(o => o.GetMatchAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchSummary(1, DateTimeOffset.Now.AddHours(3), "Championship", "England", "Leeds", "Hull City", "NS"));
        SetupAi(ValidAiJson);
        _mockAbsences.Setup(a => a.GetAsync(It.IsAny<MatchSummary>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, Broadcast: found));
        var service = CreateService();

        var stored = await service.GetForecastAsync(1, false, CancellationToken.None);
        var shown = await service.WithLiveDetailsAsync(stored, false, CancellationToken.None);

        Assert.Equal(found, stored.Absences?.Broadcast);
        Assert.Equal(expected, shown.Absences?.Broadcast);
        Assert.Equal(expected, FeaturedImportance.Outcome(1, stored).Broadcast);
    }

    // Yeniden araştırmada kanal bulunamazsa önceki tahmindeki kanal korunur; bulunursa yenisi yazılır.
    [Theory]
    [InlineData(null, "TRT Spor")]
    [InlineData("S Sport", "S Sport")]
    public async Task GetForecastAsync_KeepsKnownBroadcaster_WhenNewResearchMissesIt(string? found, string expected)
    {
        SetupMatch();
        SetupAi(ValidAiJson);
        var report = new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, Broadcast: "TRT Spor");
        _mockAbsences.SetupSequence(a => a.GetAsync(It.IsAny<MatchSummary>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(report)
            .ReturnsAsync(report with { Broadcast = found });
        var service = CreateService();

        await service.GetForecastAsync(1, false, CancellationToken.None);
        var second = await service.GetForecastAsync(1, true, CancellationToken.None);

        Assert.Equal(expected, second.Absences?.Broadcast);
    }

    [Fact]
    public async Task GetForecastAsync_ReturnsStatsOutcomesAndPredictions()
    {
        SetupMatch();
        SetupAi(ValidAiJson);

        var result = await CreateService().GetForecastAsync(1, false, CancellationToken.None);

        Assert.Equal("Ev sahibi önde.", result.Summary.Tr);
        Assert.Equal(8, result.Stats.Count); // 6 model metriği + hesaplanan toplam ve ikinci yarı gol (penaltı bu cevapta yok)
        Assert.Equal(100, result.Outcomes.Home + result.Outcomes.Draw + result.Outcomes.Away);
        Assert.Equal(5, result.Predictions.Count);
        Assert.Equal("Ev 0.5 Üst", result.Predictions[0].Label.Tr);
    }

    [Fact]
    public async Task GetForecastAsync_SendsMatchInfoWithoutOptionList()
    {
        SetupMatch();
        SetupAi(ValidAiJson);

        await CreateService().GetForecastAsync(1, false, CancellationToken.None);

        _mockAi.Verify(a => a.CompleteAsync(
            It.IsAny<string>(),
            It.Is<string>(u => u.Contains("Inter (ev)") && !u.Contains("optionId")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetForecastAsync_ThrowsForecastException_WhenAiReturnsInvalidJson()
    {
        SetupMatch();
        SetupAi("Sorry, I cannot produce JSON right now.");
        // Mesaj dili CurrentUICulture'a bağlı (Lang.T); test makinenin dilinden bağımsız olsun.
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("tr");

        var ex = await Assert.ThrowsAsync<ForecastException>(() => CreateService().GetForecastAsync(1, false, CancellationToken.None));
        Assert.Contains("JSON içermiyor", ex.Message);
    }

    [Fact]
    public async Task GetForecastAsync_ThrowsForecastException_WhenGoalExpectationMissing()
    {
        SetupMatch();
        SetupAi("""{ "summary": "x", "awayGoals": { "expected": 1.0 } }""");

        await Assert.ThrowsAsync<ForecastException>(() => CreateService().GetForecastAsync(1, false, CancellationToken.None));
    }

    [Fact]
    public async Task GetForecastAsync_RecordsAiUsage_WithTokens()
    {
        SetupMatch();
        _mockAi.Setup(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiCompletion(ValidAiJson, 800, 600));

        await CreateService().GetForecastAsync(1, false, CancellationToken.None);

        _mockUsage.Verify(u => u.RecordAsync(1,
            It.Is<AiCompletion>(c => c.InputTokens == 800 && c.OutputTokens == 600), null,
            It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetForecastAsync_RecordsFailedAiCall_WithProviderStatusCode()
    {
        SetupMatch();
        // İstemciye 503 döner, kayda sağlayıcının gerçek kodu (429) yazılır.
        _mockAi.Setup(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForecastException("quota", 503, 429));

        await Assert.ThrowsAsync<ForecastException>(() => CreateService().GetForecastAsync(1, false, CancellationToken.None));

        _mockUsage.Verify(u => u.RecordAsync(1, null, 429, It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetForecastAsync_StillReturnsForecast_WhenUsageCannotBeRecorded()
    {
        SetupMatch();
        SetupAi(ValidAiJson);
        _mockUsage.Setup(u => u.RecordAsync(It.IsAny<int>(), It.IsAny<AiCompletion?>(), It.IsAny<int?>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db down"));

        var result = await CreateService().GetForecastAsync(1, false, CancellationToken.None);

        Assert.Equal(5, result.Predictions.Count);
    }

    [Fact]
    public async Task GetForecastAsync_SendsAbsencesToAi_AndReturnsThem()
    {
        SetupMatch();
        var report = new AbsenceReport(AbsenceReport.Ready,
            [new TeamAbsence("Inter", "L. Martinez", TeamAbsence.Suspended, LocalizedText.Of("Kırmızı kart cezası", "Red card ban"))],
            [new AbsenceSource("inter.it", "https://example.com/a")], DateTimeOffset.Now);
        _mockAbsences.Setup(a => a.GetAsync(It.IsAny<MatchSummary>(), It.IsAny<CancellationToken>())).ReturnsAsync(report);
        string? userPrompt = null;
        _mockAi.Setup(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, user, _) => userPrompt = user)
            .ReturnsAsync(new AiCompletion(ValidAiJson));

        var result = await CreateService().GetForecastAsync(1, false, CancellationToken.None);

        Assert.Contains("- Inter: L. Martinez (cezalı, Kırmızı kart cezası)", userPrompt);
        Assert.Contains("- Milan: açıklanan eksik yok", userPrompt);
        // Ekranda gösterilmek üzere sonuçta da döner; kadro değerleri (SquadValues, her ligde) form satırına eklenir.
        Assert.Same(report.Players, result.Absences!.Players);
        Assert.Same(report.Sources, result.Absences.Sources);
        Assert.Equal(new[] { ("Inter", (long?)730_300_000), ("Milan", 474_350_000) },
            result.Absences.Form!.Select(f => (f.Team, f.SquadValueEur)));
    }

    /// <summary>
    /// Haberdeki skor yalnızca kendisine sorulamayan modelde kullanılır; Gemini'nin skoru kendi cevabından gelir.
    /// </summary>
    [Fact]
    public async Task PublishedAiScores_FillOnlyModelsThatWereNotAsked()
    {
        SetupMatch();
        var grok = new AiScore(AiScore.Grok, 3, 1, "Haber", "https://haber.example/derbi");
        _mockAbsences.Setup(a => a.GetAsync(It.IsAny<MatchSummary>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, AiScores: [grok, new AiScore(AiScore.Gemini, 0, 0, "Haber", "https://haber.example/derbi")]));
        SetupAi(ValidAiJson.TrimEnd()[..^1] + ",\"score\":{\"home\":2,\"away\":1}}");

        var result = await CreateService().GetForecastAsync(1, false, CancellationToken.None);

        Assert.Equal([new AiScore(AiScore.Gemini, 2, 1), grok], result.Insights!.AiScores);
    }

    [Fact]
    public async Task GetForecastAsync_StillForecasts_WhenAbsencesFail()
    {
        SetupMatch();
        _mockAbsences.Setup(a => a.GetAsync(It.IsAny<MatchSummary>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("search down"));
        string? userPrompt = null;
        _mockAi.Setup(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, user, _) => userPrompt = user)
            .ReturnsAsync(new AiCompletion(ValidAiJson));

        var result = await CreateService().GetForecastAsync(1, false, CancellationToken.None);

        Assert.Equal(5, result.Predictions.Count);
        Assert.Contains("Eksik oyuncular: bilgi alınamadı.", userPrompt);
        Assert.Equal(AbsenceReport.Unavailable, result.Absences!.State);
    }

    [Fact]
    public void ForecastCacheTtl_EndsAtMatchDayStart_WhenAbsencesPending()
    {
        var now = new DateTime(2026, 11, 26, 20, 0, 0);
        var match = new MatchSummary(1, new DateTimeOffset(2026, 11, 28, 21, 0, 0, TimeSpan.FromHours(3)), "Süper Lig", "Turkey", "A", "B", "NS");
        var service = CreateServiceWith(cacheMinutes: 1440 * 7);

        // 26.11 20:00 => 28.11 00:00 = 28 saat (yedi günlük ayar yerine)
        Assert.Equal(TimeSpan.FromHours(28), service.ForecastCacheTtl(match, AbsenceReport.PendingReport(), now));
    }

    [Fact]
    public void ForecastCacheTtl_EndsAtMatchDayStart_WhenAbsencesPreliminary()
    {
        var now = new DateTime(2026, 11, 27, 20, 0, 0);
        var match = new MatchSummary(1, new DateTimeOffset(2026, 11, 28, 21, 0, 0, TimeSpan.FromHours(3)), "Süper Lig", "Turkey", "A", "B", "NS");
        var service = CreateServiceWith(cacheMinutes: 1440);
        var preliminary = new AbsenceReport(AbsenceReport.Preliminary, [], [], DateTimeOffset.Now);

        // 27.11 20:00 => 28.11 00:00 = 4 saat: maç günü tahmin kesinleşen eksiklerle yeniden üretilir.
        Assert.Equal(TimeSpan.FromHours(4), service.ForecastCacheTtl(match, preliminary, now));
    }

    [Fact]
    public void ForecastCacheTtl_RefreshesDaily_WhenPreliminaryAndMatchIsDaysAway()
    {
        var now = new DateTime(2026, 11, 24, 20, 0, 0);
        var match = new MatchSummary(1, new DateTimeOffset(2026, 11, 28, 21, 0, 0, TimeSpan.FromHours(3)), "Süper Lig", "Turkey", "A", "B", "NS");
        var service = CreateServiceWith(cacheMinutes: 1440 * 7);
        var preliminary = new AbsenceReport(AbsenceReport.Preliminary, [], [], DateTimeOffset.Now);

        // Maç 4 gün sonra: ön bilgi günde bir yenilendiği için tahmin de 24 saatte bir güncellenir.
        Assert.Equal(TimeSpan.FromHours(24), service.ForecastCacheTtl(match, preliminary, now));
    }

    [Fact]
    public void ForecastCacheTtl_IsLimitedByAbsenceRefresh_OnMatchDay()
    {
        var match = new MatchSummary(1, DateTimeOffset.Now.AddHours(5), "Süper Lig", "Turkey", "A", "B", "NS");
        var service = CreateServiceWith(cacheMinutes: 1440);
        var ready = new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now);

        Assert.Equal(TimeSpan.FromMinutes(240), service.ForecastCacheTtl(match, ready, DateTime.Now));
        Assert.Equal(TimeSpan.FromMinutes(1440), service.ForecastCacheTtl(match, AbsenceReport.UnavailableReport(), DateTime.Now));
    }

    private ForecastService CreateServiceWith(int cacheMinutes) => new(
        _mockOdds.Object, _mockAi.Object, _cache, _mockStore.Object, _mockUsage.Object, _mockAbsences.Object,
        Options.Create(new AiOptions { CacheMinutes = cacheMinutes }),
        Options.Create(new AbsencesOptions { CacheMinutes = 240 }),
        Options.Create(new ForecastOptions { PredictionCount = 5 }),
        NullLogger<ForecastService>.Instance);

    [Fact]
    public async Task GetForecastAsync_Throws404_WhenMatchNotFound()
    {
        _mockOdds.Setup(o => o.GetMatchAsync(99, It.IsAny<CancellationToken>())).ReturnsAsync((MatchSummary?)null);

        var ex = await Assert.ThrowsAsync<ForecastException>(() => CreateService().GetForecastAsync(99, false, CancellationToken.None));
        Assert.Equal(404, ex.StatusCode);
    }

    [Fact]
    public async Task GetForecastAsync_UsesCachedResult_WhenRefreshIsFalse()
    {
        SetupMatch(5);
        SetupAi(ValidAiJson);
        var service = CreateService();

        var first = await service.GetForecastAsync(5, false, CancellationToken.None);
        var second = await service.GetForecastAsync(5, false, CancellationToken.None);

        // Redis JSON sakladığı için aynı instance değil, aynı içerik döner.
        Assert.Equal(first.GeneratedAt, second.GeneratedAt);
        Assert.Equal(first.Stats.Count, second.Stats.Count);
        _mockAi.Verify(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetForecastAsync_SavesGeneratedForecastOnce_NotCachedOnes()
    {
        SetupMatch(7);
        SetupAi(ValidAiJson);
        var service = CreateService();

        var result = await service.GetForecastAsync(7, false, CancellationToken.None, "azat");
        await service.GetForecastAsync(7, false, CancellationToken.None, "ali"); // Redis'ten gelir: görüntüleme
        await service.GetForecastAsync(7, false, CancellationToken.None, ForecastInitiators.Prewarm); // iş: kaydedilmez
        await service.GetForecastAsync(7, false, CancellationToken.None, ForecastInitiators.SchedulerRun("azat")); // Elle gece işi: kaydedilmez

        // Üretim başına bir işlem kaydı (başlatan ve UUIDv7 kimlikle); önbellekten dönen cevap yalnızca kullanıcıda görüntüleme.
        _mockStore.Verify(s => s.SaveAsync(
            It.Is<ForecastResult>(r => r.Match.Id == 7 && r.GeneratedAt == result.GeneratedAt),
            It.Is<ForecastRequestInfo>(i => i.InitiatedBy == "azat" && i.UniqueId.Version == 7),
            It.IsAny<CancellationToken>()), Times.Once);
        _mockStore.Verify(s => s.SaveViewAsync(
            It.Is<ForecastView>(v => v.FixtureId == 7 && v.Kickoff == result.Match.Kickoff),
            It.Is<ForecastRequestInfo>(i => i.InitiatedBy == "ali"),
            It.IsAny<CancellationToken>()), Times.Once);
        _mockStore.Verify(s => s.SaveViewAsync(It.IsAny<ForecastView>(), It.IsAny<ForecastRequestInfo>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetForecastAsync_ReturnsForecast_WhenStoreFails()
    {
        // Veritabanı hatası kullanıcıya tahmin dönülmesini engellememeli (fail-open).
        SetupMatch(8);
        SetupAi(ValidAiJson);
        _mockStore.Setup(s => s.SaveAsync(It.IsAny<ForecastResult>(), It.IsAny<ForecastRequestInfo?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db down"));

        var result = await CreateService().GetForecastAsync(8, false, CancellationToken.None);

        Assert.Equal(8, result.Match.Id);
        Assert.NotEmpty(result.Predictions);
    }

    // ---- Okuma anı: maç öncesi yenileme zamanı ve resmi 11 ----

    private static ForecastResult Result(MatchSummary match, DateTimeOffset generatedAt) =>
        new(match, LocalizedText.Of("x", "x"), new OutcomeProbabilities(50, 25, 25, 55, null, null, null), [], [], generatedAt);

    // Kullanıcı isteği (useSaved): önbellek boşsa veritabanındaki tahmin döner; Gemini (tahmin + araştırma) çağrılmaz.
    [Fact]
    public async Task GetForecastAsync_ReturnsSavedForecast_WithoutAi_WhenUseSaved()
    {
        var match = new MatchSummary(13, DateTimeOffset.Now.AddHours(5), "Süper Lig", "Turkey", "Galatasaray", "Rizespor", "NS");
        _mockOdds.Setup(o => o.GetMatchAsync(13, It.IsAny<CancellationToken>())).ReturnsAsync(match);
        var generatedAt = DateTimeOffset.Now.AddHours(-6);
        _mockStore.Setup(s => s.GetSavedAsync(13, It.IsAny<CancellationToken>())).ReturnsAsync(Result(match, generatedAt));
        SetupAi(ValidAiJson);

        var result = await CreateService().GetForecastAsync(13, false, CancellationToken.None, "ali", useSaved: true);

        Assert.Equal(generatedAt, result.GeneratedAt);
        _mockAi.Verify(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockAbsences.Verify(a => a.GetAsync(It.IsAny<MatchSummary>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // Ana sayfa öne çıkan maçlar: önbellek yoksa kayıttan okunur, AI çağrılmaz; tahmin yoksa null.
    [Fact]
    public async Task GetStoredForecastAsync_ReadsSavedForecast_WithoutAi()
    {
        var match = new MatchSummary(15, DateTimeOffset.Now.AddHours(5), "Süper Lig", "Turkey", "Galatasaray", "Rizespor", "NS");
        _mockStore.Setup(s => s.GetSavedAsync(15, It.IsAny<CancellationToken>())).ReturnsAsync(Result(match, DateTimeOffset.Now));
        var service = CreateService();

        var outcomes = (await service.GetStoredForecastAsync(15, CancellationToken.None))!.Outcomes;

        Assert.Equal((50, 25, 25), (outcomes!.Home, outcomes.Draw, outcomes.Away));
        Assert.Null(await service.GetStoredForecastAsync(16, CancellationToken.None));
        _mockAi.Verify(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // İşler (useSaved yok): önbellek düştüyse kayıtlı tahmin olsa da yeniden üretilir.
    [Fact]
    public async Task GetForecastAsync_RegeneratesForJobs_EvenWhenSaved()
    {
        var match = new MatchSummary(14, DateTimeOffset.Now.AddHours(5), "Süper Lig", "Turkey", "Galatasaray", "Rizespor", "NS");
        _mockOdds.Setup(o => o.GetMatchAsync(14, It.IsAny<CancellationToken>())).ReturnsAsync(match);
        _mockStore.Setup(s => s.GetSavedAsync(14, It.IsAny<CancellationToken>())).ReturnsAsync(Result(match, DateTimeOffset.Now.AddHours(-6)));
        SetupAi(ValidAiJson);

        await CreateService().GetForecastAsync(14, false, CancellationToken.None, ForecastInitiators.PreMatch);

        _mockAi.Verify(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // Bitmiş maç (bağlantıyla ya da yenileyle açılsa da): yeni analiz yok; kayıtlı tahmin varsa o, yoksa 409.
    [Fact]
    public async Task GetForecastAsync_DoesNotAnalyseFinishedMatch_WhenNothingSaved()
    {
        _mockOdds.Setup(o => o.GetMatchAsync(5, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchSummary(5, DateTimeOffset.Now.AddHours(-3), "Süper Lig", "Turkey", "Galatasaray", "Rizespor", "FT", HomeGoals: 2, AwayGoals: 0));

        var ex = await Assert.ThrowsAsync<ForecastException>(() => CreateService().GetForecastAsync(5, false, CancellationToken.None, "ali"));

        Assert.Equal(409, ex.StatusCode);
        _mockAi.Verify(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // Kayıtlı tahmin bu uçtan dönmez (ayrı uç: forecast/saved): veritabanında olsa da 409; Gemini / arama çağrılmaz.
    [Fact]
    public async Task GetForecastAsync_DoesNotShowSavedForecast_ForFinishedMatch()
    {
        var finished = new MatchSummary(6, DateTimeOffset.Now.AddHours(-3), "Süper Lig", "Turkey", "Galatasaray", "Rizespor", "FT", HomeGoals: 2, AwayGoals: 0);
        _mockOdds.Setup(o => o.GetMatchAsync(6, It.IsAny<CancellationToken>())).ReturnsAsync(finished);
        _mockStore.Setup(s => s.GetSavedAsync(6, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result(finished with { Status = "NS" }, DateTimeOffset.Now.AddHours(-6)));

        var ex = await Assert.ThrowsAsync<ForecastException>(() => CreateService().GetForecastAsync(6, true, CancellationToken.None, "ali"));

        Assert.Equal(409, ex.StatusCode);
        Assert.Contains("yeni analiz yapılmaz", ex.Message);
        _mockAi.Verify(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockAbsences.Verify(a => a.GetAsync(It.IsAny<MatchSummary>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("NS", null, 10, null)]          // Başlamadı
    [InlineData("1H", 30, 30, null)]
    [InlineData("HT", 45, 60, null)]            // Devre arası: açık (ikinci yarı analizi bu sırada üretilir)
    [InlineData("2H", 60, 75, null)]            // Tam 60: henüz geçmedi
    [InlineData("2H", 61, 76, "late")]
    [InlineData("2H", null, 80, "late")]        // Dakika yok: 80 - 15 = 65
    [InlineData("ET", 95, 110, "late")]
    [InlineData("FT", null, 120, "finished")]
    [InlineData("NS", null, 200, "finished")]   // 3 saat sonra hâlâ NS
    [InlineData("PST", null, -60, "cancelled")]
    [InlineData("CANC", null, 30, "cancelled")]
    [InlineData("INT", 69, 85, "suspended")]    // Kesinti (hava, saha olayı)
    [InlineData("SUSP", 20, 25, "suspended")]   // Askıya alındı: ilk yarıda bile kapalı
    public void ClosedReason_FollowsStatusAndMinute(string status, int? elapsed, int minutesSinceKickoff, string? expected)
    {
        var now = DateTimeOffset.Now;
        var match = new MatchSummary(1, now.AddMinutes(-minutesSinceKickoff), "Süper Lig", "Turkey", "A", "B", status, Elapsed: elapsed);

        Assert.Equal(expected, ForecastService.ClosedReason(match, now));
    }

    // Önbellekte hazır tahmin olsa da maç 60. dakikayı geçtiyse dönmez.
    [Fact]
    public async Task GetForecastAsync_HidesCachedForecast_AfterMinute60()
    {
        SetupMatch(12);
        SetupAi(ValidAiJson);
        var service = CreateService();
        await service.GetForecastAsync(12, false, CancellationToken.None, "azat");
        _mockOdds.Setup(o => o.GetMatchAsync(12, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchSummary(12, DateTimeOffset.Now.AddMinutes(-80), "Serie A", "Italy", "Inter", "Milan", "2H", Elapsed: 64));

        // Kayıttaki maç bilgisinin başlama saati ileride olduğu için ek kontrol yapılmaz; burada başlama saatini geçmişe alıyoruz.
        var cached = await _cache.GetAsync<ForecastResult>(ForecastService.CacheKey(12));
        await _cache.SetAsync(ForecastService.CacheKey(12), cached! with { Match = cached.Match with { Kickoff = DateTimeOffset.Now.AddMinutes(-80) } }, TimeSpan.FromHours(1));

        var ex = await Assert.ThrowsAsync<ForecastException>(() => service.GetForecastAsync(12, false, CancellationToken.None, "ali"));

        Assert.Equal(409, ex.StatusCode);
        Assert.Contains("60. dakikayı geçti", ex.Message);
    }

    [Fact]
    public async Task WithLiveDetails_ReplacesFormWithApiResults()
    {
        var kickoff = DateTimeOffset.Now.AddHours(-3);
        var match = new MatchSummary(11, kickoff, "DFB Pokal", "Germany", "Bayern München", "Hertha BSC", "FT", HomeGoals: 6, AwayGoals: 1,
            HomeTeamId: 157, AwayTeamId: 159);
        var report = AbsenceReport.UnavailableReport() with
        {
            Form = [new TeamForm("Bayern München", "WWDLD", 2, null, null, null), new TeamForm("Hertha BSC", "WWWWW", 1, null, null, null)]
        };
        _mockOdds.Setup(o => o.GetRecentMatchesAsync(157, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new TeamRecentMatch(kickoff, "DFB Pokal", "W"), new TeamRecentMatch(kickoff.AddDays(-4), "Bundesliga", "W") });
        _mockOdds.Setup(o => o.GetRecentMatchesAsync(159, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new TeamRecentMatch(kickoff, "DFB Pokal", "L") });

        var result = await CreateService().WithLiveDetailsAsync(Result(match, kickoff.AddHours(-6)) with { Absences = report }, false, CancellationToken.None);

        Assert.Equal(new[] { "WW", "L" }, result.Absences!.Form!.Select(f => f.Last5));
        Assert.Equal(2, result.Absences.Form![0].LeaguePosition); // Gemini'nin diğer alanları korunur
    }

    private const string SecondHalfJson = """{"homeGoals": 0.9, "awayGoals": 0.6, "corners": 4.4, "yellowCards": 2.3, "summary": "Ev sahibi baskılı.", "summaryEn": "Hosts pressing."}""";

    private void SetupStatus(int id, string status, int home = 1, int away = 0) =>
        _mockOdds.Setup(o => o.GetMatchAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchSummary(id, DateTimeOffset.Now.AddMinutes(-50), "Serie A", "Italy", "Inter", "Milan", status,
                HomeGoals: home, AwayGoals: away, HalftimeHome: status == "1H" ? null : home, HalftimeAway: status == "1H" ? null : away));

    // Devre arasında bir kez üretilir; sonra (ikinci yarıda da) aynısı döner, AI tekrar çağrılmaz.
    [Fact]
    public async Task GetSecondHalfAsync_ProducesOnceAtHalfTime_ThenReturnsSame()
    {
        SetupMatch(8);
        SetupAi(ValidAiJson);
        var service = CreateService();
        await service.GetForecastAsync(8, false, CancellationToken.None, "azat"); // Maç öncesi tahmin

        SetupStatus(8, "HT", 1, 0);
        SetupAi(SecondHalfJson);
        var first = await service.GetSecondHalfAsync(8, "ali", CancellationToken.None);
        SetupStatus(8, "2H", 2, 0);
        var second = await service.GetSecondHalfAsync(8, "veli", CancellationToken.None);

        Assert.NotNull(first.SecondHalf);
        Assert.Equal((1, 0), (first.SecondHalf!.HalftimeHome, first.SecondHalf.HalftimeAway));
        Assert.Equal(first.SecondHalf.GeneratedAt, second.SecondHalf!.GeneratedAt);
        _mockAi.Verify(a => a.CompleteAsync(SecondHalfPrompt.System, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        _mockUsage.Verify(u => u.RecordPurposeAsync(8, "SecondHalf", It.IsAny<AiCompletion>(), null, It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
        _mockStore.Verify(s => s.SaveAsync(It.Is<ForecastResult>(r => r.SecondHalf != null),
            It.Is<ForecastRequestInfo>(i => i.Kind == ForecastRequestKind.SecondHalf && i.InitiatedBy == "ali"), It.IsAny<CancellationToken>()), Times.Once);

        // Tahmin sonradan yeniden üretilse de ikinci yarı analizi korunur.
        SetupStatus(8, "2H", 2, 0);
        SetupAi(ValidAiJson);
        var refreshed = await service.GetForecastAsync(8, true, CancellationToken.None, "azat");
        Assert.Equal(first.SecondHalf.GeneratedAt, refreshed.SecondHalf!.GeneratedAt);
    }

    [Theory]
    [InlineData("1H", "devre arasında açılır")]
    [InlineData("2H", "yalnızca devre arasında üretilir")]
    [InlineData("FT", "yalnızca devre arasında üretilir")]
    public async Task GetSecondHalfAsync_RefusesOutsideHalfTime(string status, string message)
    {
        SetupMatch(9);
        SetupAi(ValidAiJson);
        var service = CreateService();
        await service.GetForecastAsync(9, false, CancellationToken.None, "azat");
        SetupStatus(9, status);

        var ex = await Assert.ThrowsAsync<ForecastException>(() => service.GetSecondHalfAsync(9, "ali", CancellationToken.None));

        Assert.Equal(409, ex.StatusCode);
        Assert.Contains(message, ex.Message);
        _mockAi.Verify(a => a.CompleteAsync(SecondHalfPrompt.System, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetSecondHalfAsync_RequiresPreMatchForecast()
    {
        SetupStatus(10, "HT");

        var ex = await Assert.ThrowsAsync<ForecastException>(() => CreateService().GetSecondHalfAsync(10, "ali", CancellationToken.None));

        Assert.Equal(409, ex.StatusCode);
        _mockAi.Verify(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task WithLiveDetails_AddsPreMatchRefreshTime_OnlyWhenScheduledAndNotYetDue()
    {
        var kickoff = DateTimeOffset.Now.AddHours(3);
        var match = new MatchSummary(1, kickoff, "Serie A", "Italy", "Inter", "Milan", "NS");
        var service = CreateService();

        var scheduled = await service.WithLiveDetailsAsync(Result(match, DateTimeOffset.Now), true, CancellationToken.None);
        var notScheduled = await service.WithLiveDetailsAsync(Result(match, DateTimeOffset.Now), false, CancellationToken.None);
        var soon = await service.WithLiveDetailsAsync(Result(match with { Kickoff = DateTimeOffset.Now.AddMinutes(30) }, DateTimeOffset.Now), true, CancellationToken.None);

        Assert.Equal(kickoff.AddMinutes(-45), scheduled.PreMatchRefreshAt);
        Assert.Null(notScheduled.PreMatchRefreshAt);
        Assert.Null(soon.PreMatchRefreshAt); // Yenileme zamanı geçti
        // Maça 3 saat varken resmi 11 sorulmaz (henüz açıklanmaz; kota harcanmasın).
        _mockOdds.Verify(o => o.GetLineupsAsync(1, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Tahminden sonra yayımlanan haberin skoru okunurken eklenir; tahminin kendi skoru değişmez.
    /// </summary>
    [Fact]
    public async Task WithLiveDetails_AddsAiScoresPublishedLater()
    {
        var match = new MatchSummary(1, DateTimeOffset.Now.AddDays(-1), "Serie A", "Italy", "Inter", "Milan", "FT");
        var cache = new InMemoryRedisCacheService();
        await cache.SetAsync(CacheKeys.ScoreNews, new List<ScoreArticle>
        {
            new("https://haber.example/1", "https://haber.example/1", "Haber", $"{match.Kickoff:yyyy-MM-dd}", "inter milan", "gemini: 0-0 kumru: inter 3-1 milan")
        });
        var news = new ScoreNews(Mock.Of<IPublishedScoreChecker>(), cache, new ConfigurationBuilder().Build(), NullLogger<ScoreNews>.Instance, TimeProvider.System);
        var own = new AiScore(AiScore.Gemini, 2, 1);
        var forecast = Result(match, DateTimeOffset.Now.AddDays(-2)) with { Insights = new MatchInsights([], [], [own], [], [], [], null) };

        var result = await CreateService(scoreNews: news).WithLiveDetailsAsync(forecast, false, CancellationToken.None);

        Assert.Equal([own, new AiScore(AiScore.Kumru, 3, 1, "Haber", "https://haber.example/1")], result.Insights!.AiScores);
    }

    // Muhtemel 11 ve yedeklere sezon ortalaması okunurken yazılır: önce numarayla, numarasız oyuncu tam adıyla; puanı olmayan değişmez.
    [Fact]
    public async Task WithLiveDetails_AddsSeasonRatings_ToTheProbableLineup()
    {
        var match = new MatchSummary(1, DateTimeOffset.Now.AddHours(20), "Serie A", "Italy", "Inter", "Milan", "NS") { HomeTeamId = 10, AwayTeamId = 11, Season = 2026 };
        var lineup = new TeamLineup("Inter", "3-5-2", [new("L. Martinez", PlayerId: 1), new("Nicolo Barella"), new("Yeni Oyuncu", PlayerId: 3)], TeamLineup.Probable,
            Substitutes: [new("Yedek", PlayerId: 4)]);
        _mockOdds.Setup(o => o.GetPlayerSeasonStatsAsync(10, 2026, It.IsAny<CancellationToken>())).ReturnsAsync((IReadOnlyList<PlayerSeasonStats>)
            [new(1, "Lautaro Martinez", 15, 15, 1300, 9, 3, 7.416), new(2, "Nicolo Barella", 15, 14, 1200, 2, 5, 7.1), new(3, "Yeni Oyuncu", 1, 0, 5, 0, 0, null),
             new(4, "Yedek", 6, 1, 200, 0, 0, 6.6)]);
        var forecast = Result(match, DateTimeOffset.Now.AddHours(-2)) with { Absences = AbsenceReport.UnavailableReport() with { Lineups = [lineup] } };

        var result = await CreateService().WithLiveDetailsAsync(forecast, false, CancellationToken.None);

        var rated = Assert.Single(result.Absences!.Lineups!);
        Assert.Equal([7.42, 7.1, null], rated.Players.Select(p => p.Rating));
        Assert.Equal(6.6, Assert.Single(rated.Substitutes!).Rating);
        Assert.Null(result.Lineups);
    }

    [Fact]
    public async Task WithLiveDetails_AttachesOfficialLineups_NearKickoff()
    {
        var match = new MatchSummary(1, DateTimeOffset.Now.AddMinutes(25), "Serie A", "Italy", "Inter", "Milan", "NS");
        var lineup = new TeamLineup("Inter", "3-5-2", Enumerable.Range(1, 11).Select(i => new LineupPlayer($"P{i}")).ToList(), TeamLineup.Official);
        _mockOdds.Setup(o => o.GetLineupsAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync((IReadOnlyList<TeamLineup>)[lineup]);

        var result = await CreateService().WithLiveDetailsAsync(Result(match, DateTimeOffset.Now.AddHours(-2)), true, CancellationToken.None);

        Assert.Same(lineup, Assert.Single(result.Lineups!));
        Assert.True(result.LineupsAfterForecast); // Tahmin bu 11'le üretilmedi: "resmi 11 ile güncellendi" yazılmaz
    }

    [Fact]
    public async Task WithLiveDetails_RefreshesStaleStatus_AfterKickoff()
    {
        // Tahmin maç öncesi üretildi (NS); maç bitti. Bağlantıyla açılınca başlık skoru gösterebilsin diye güncel durum gelir.
        var kickoff = DateTimeOffset.Now.AddHours(-3);
        var stale = new MatchSummary(3, kickoff, "Serie A", "Italy", "Inter", "Milan", "NS");
        var finished = stale with { Status = "FT", HomeGoals = 4, AwayGoals = 1, HalftimeHome = 2, HalftimeAway = 0 };
        _mockOdds.Setup(o => o.GetMatchAsync(3, It.IsAny<CancellationToken>())).ReturnsAsync(finished);

        var result = await CreateService().WithLiveDetailsAsync(Result(stale, kickoff.AddHours(-5)), true, CancellationToken.None);
        var again = await CreateService().WithLiveDetailsAsync(result, true, CancellationToken.None);

        Assert.Equal(finished, result.Match);
        Assert.Equal(finished, again.Match);
        _mockOdds.Verify(o => o.GetMatchAsync(3, It.IsAny<CancellationToken>()), Times.Once); // Bitmiş maç tekrar sorulmaz
    }
}
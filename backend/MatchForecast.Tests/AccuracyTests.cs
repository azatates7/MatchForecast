using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MatchForecast.Api.Controllers;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Accuracy;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatchForecast.Tests;

// İsabet takibi: seçeneklerin skora göre değerlendirilmesi, rapor hesabı, sonuç toplama ve yetkili rapor endpoint'i.
public class AccuracyTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly DateTime Kickoff = new(2026, 11, 20, 20, 0, 0);

    // ---------- PredictionSettler ----------

    [Theory]
    [InlineData("Match Winner", "Home", 2, 1, true)]
    [InlineData("Match Winner", "Draw", 2, 1, false)]
    [InlineData("Double Chance", "Draw/Away", 1, 1, true)]
    [InlineData("Double Chance", "Home/Away", 1, 1, false)]
    [InlineData("Goals Over/Under", "Over 2.5", 2, 1, true)]
    [InlineData("Goals Over/Under", "Under 2.5", 2, 1, false)]
    [InlineData("Both Teams Score", "Yes", 2, 0, false)]
    [InlineData("Both Teams Score", "No", 2, 0, true)]
    [InlineData("Home Team Goals", "Over 1.5", 2, 0, true)]
    [InlineData("Away Team Goals", "Under 0.5", 2, 0, true)]
    [InlineData("First Half Winner", "Away", 2, 1, true)]    // İlk yarı 0-1
    [InlineData("Goals Over/Under First Half", "Over 0.5", 2, 1, true)]
    [InlineData("Goals Over/Under Second Half", "Over 1.5", 2, 1, true)]   // İkinci yarı 3 − 1 = 2 gol
    [InlineData("Goals Over/Under Second Half", "Under 0.5", 0, 1, true)]  // İkinci yarı golsüz
    public void Settle_UsesFullTimeAndHalfTimeScores(string market, string selection, int home, int away, bool expected)
    {
        var result = Result(1, home, away, htHome: 0, htAway: 1);

        Assert.Equal(expected, PredictionSettler.Settle(market, selection, result));
    }

    [Theory]
    [InlineData("Yellow Cards Over/Under", "Over 3.5")] // Sarı kart istatistiği yok
    [InlineData("First Half Winner", "Home")]           // İlk yarı skoru yok
    [InlineData("Goals Over/Under Second Half", "Over 0.5")] // İlk yarı skoru yok, ikinci yarı hesaplanamaz
    [InlineData("Unknown", "Home")]
    public void Settle_ReturnsNull_WhenItCannotBeDecided(string market, string selection)
    {
        Assert.Null(PredictionSettler.Settle(market, selection, Result(1, 1, 0)));
    }

    [Theory]
    [InlineData("Over 3.5", true)]   // 2 + 3 = 5 sarı
    [InlineData("Under 4.5", false)]
    public void Settle_YellowCards_UsesBothTeamsCards(string selection, bool expected)
    {
        var result = Result(1, 1, 0);
        result.HomeYellowCards = 2;
        result.AwayYellowCards = 3;

        Assert.Equal(expected, PredictionSettler.Settle("Yellow Cards Over/Under", selection, result));
    }

    // ---------- AccuracyReportBuilder ----------

    [Fact]
    public void Build_ComputesResultAccuracy_Brier_Calibration_AndAbsenceGroups()
    {
        var forecasts = new List<AccuracyForecast>
        {
            // 1) Ev %60 => 2-1 tuttu; 2 seçenekten 1'i tuttu; eksik listesiyle üretildi.
            Forecast(1, (60, 25, 15), absences: "Ready",
                ("Match Winner", "Home", 60), ("Goals Over/Under", "Under 2.5", 72), ("Yellow Cards Over/Under", "Over 3.5", 66)),
            // 2) Deplasman %50 => 1-1 tutmadı; KG Var tuttu; eksik listesi yoktu.
            Forecast(2, (20, 30, 50), absences: "Unavailable", ("Both Teams Score", "Yes", 64)),
            Forecast(3, (40, 30, 30), absences: null),                 // Sonuç yok => bekliyor
            Forecast(4, (40, 30, 30), absences: null),                 // Ertelendi => void
            Forecast(5, (40, 30, 30), absences: null, generatedAfterKickoff: true) // Maç başladıktan sonra üretildi
        };
        var results = new Dictionary<int, MatchResult>
        {
            [1] = Result(1, 2, 1, 1, 0),
            [2] = Result(2, 1, 1, 0, 0),
            [4] = new() { FixtureId = 4, Status = "PST" },
            [5] = Result(5, 0, 0, 0, 0)
        };

        var report = AccuracyReportBuilder.Build(forecasts, results, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        var t = report.Totals;
        Assert.Equal((5, 3, 1, 1, 0), (t.Forecasts, t.Evaluated, t.Pending, t.Void, t.Excluded));
        Assert.Equal((1, 33.3), (t.ResultHits, t.ResultAccuracy));
        // Brier: (0.4² + 0.25² + 0.15²) = 0.245, (0.2² + 0.7² + 0.5²) = 0.78 ve (0.4² + 0.7² + 0.3²) = 0.74 => ortalama 0.588
        Assert.InRange(t.BrierScore!.Value, 0.588, 0.589);
        Assert.Equal((3, 2, 66.7, 1), (t.Picks, t.PickHits, t.PickHitRate, t.UnsettledPicks));

        // 60 ve 64 aynı aralıkta (biri tuttu), 72 tutmadı (2-1 = 3 gol).
        var b60 = Assert.Single(report.Calibration, b => b.From == 60);
        Assert.Equal((2, 2, 100.0), (b60.Picks, b60.Hits, b60.HitRate));
        var b70 = Assert.Single(report.Calibration, b => b.From == 70);
        Assert.Equal((1, 0, 0.0), (b70.Picks, b70.Hits, b70.HitRate));

        var with = Assert.Single(report.ByAbsences, g => g.Key == "WithAbsences");
        Assert.Equal((1, 1, 100.0), (with.Matches, with.ResultHits, with.ResultAccuracy));
        var without = Assert.Single(report.ByAbsences, g => g.Key == "WithoutAbsences");
        Assert.Equal((2, 0, 0.0), (without.Matches, without.ResultHits, without.ResultAccuracy));

        Assert.Equal(new[] { 5, 2, 1 }, report.Recent.Select(r => r.FixtureId)); // En yeni önce; maç başladıktan sonra üretilen (5) de listede ve toplamda
        Assert.Equal(("2-1", "1-0", "Home", true), (report.Recent[2].Score, report.Recent[2].HalfTimeScore, report.Recent[2].PredictedResult, report.Recent[2].ResultHit));
        Assert.Equal("Maç sonucu", Assert.Single(report.Markets, m => m.Market == "Match Winner").Label.Tr);

        // İlk iki maç aynı gün (20 Kasım): günlük satır seçilmiş tahminlerin toplamı. 5. maç ertesi gün, seçilmiş tahmini yok.
        Assert.Equal(2, report.Daily!.Count);
        var day = report.Daily[0];
        Assert.Equal((new DateOnly(2026, 11, 20), 3, 2, 66.7), (day.Date, day.Picks, day.Hits, day.HitRate));
    }

    // ---------- ResultSettlementWorker ----------

    [Fact]
    public async Task SettleAsync_AsksMatch_115MinutesAfterKickoff()
    {
        var now = new DateTime(2026, 11, 27, 23, 0, 0);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AppDbContext(options);
        db.Forecasts.AddRange(
            Record(1, now - ResultSettlementWorker.SettleAfterKickoff), // 21:05 başladı => sorulur
            Record(2, now.AddMinutes(-114)));                             // Henüz erken
        await db.SaveChangesAsync();
        var provider = new FakeResultProvider(new FixtureResult(1, "FT", 1, 0, 0, 0));

        var (requested, saved) = await ResultSettlementWorker.SettleAsync(db, provider, new AccuracyOptions(), now, CancellationToken.None);

        Assert.Equal((1, 1), (requested, saved));
        Assert.Equal(new[] { 1 }, provider.Requested);
    }

    [Fact]
    public async Task SettleAsync_SavesFinishedAndVoidMatches_SkipsLiveAndOld()
    {
        var now = new DateTime(2026, 11, 27, 12, 0, 0);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AppDbContext(options);
        db.Forecasts.AddRange(
            Record(1, now.AddHours(-20)),  // Bitti
            Record(2, now.AddHours(-18)),  // Ertelendi
            Record(3, now.AddHours(-3)),   // Hâlâ canlı görünüyor
            Record(4, now.AddHours(-1)),   // 115 dk dolmadı => sorulmaz
            Record(5, now.AddDays(-10)),   // LookbackDays dışında => vazgeçildi
            Record(6, now.AddHours(-30)));  // Sonucu zaten var
        db.MatchResults.Add(new MatchResult { FixtureId = 6, Status = "FT", HomeGoals = 0, AwayGoals = 0, HomeYellowCards = 1, AwayYellowCards = 2 });
        await db.SaveChangesAsync();

        var provider = new FakeResultProvider(
            new FixtureResult(1, "FT", 2, 1, 1, 1),
            new FixtureResult(2, "PST", null, null, null, null),
            new FixtureResult(3, "2H", 1, 0, 1, 0));

        var (requested, saved) = await ResultSettlementWorker.SettleAsync(db, provider, new AccuracyOptions(), now, CancellationToken.None);

        Assert.Equal((3, 2), (requested, saved));
        Assert.Equal(new[] { 1, 2, 3 }, provider.Requested.Order());
        var finished = await db.MatchResults.SingleAsync(r => r.FixtureId == 1);
        Assert.Equal(("FT", 2, 1, 1, 1), (finished.Status, finished.HomeGoals, finished.AwayGoals, finished.HalfTimeHomeGoals, finished.HalfTimeAwayGoals));
        var postponed = await db.MatchResults.SingleAsync(r => r.FixtureId == 2);
        Assert.Null(postponed.HomeGoals);
        Assert.False(await db.MatchResults.AnyAsync(r => r.FixtureId == 3));
    }

    [Fact]
    public async Task SettleAsync_UpdatesPostponedMatch_WhenItIsPlayedLater()
    {
        // Ertelenen maç ("PST") kesin sonuç değildir: tekrar sorulur, oynanınca aynı satır skorla güncellenir, işlem kaydındaki "PST" de skora döner.
        var now = new DateTime(2026, 12, 17, 23, 0, 0);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AppDbContext(options);
        db.Forecasts.AddRange(Record(1, now.AddDays(-2)), Record(2, now.AddDays(-2)));
        db.MatchResults.AddRange(
            new MatchResult { FixtureId = 1, Status = "PST" },
            new MatchResult { FixtureId = 2, Status = "PST" });
        db.ForecastRequests.Add(new ForecastRequest { UniqueId = Guid.CreateVersion7(), FixtureId = 1, InitiatedBy = "azat", RequestedAt = now, MatchStartDate = now, MatchResultScore = "PST" });
        await db.SaveChangesAsync();
        var provider = new FakeResultProvider(
            new FixtureResult(1, "FT", 2, 1, 1, 0),
            new FixtureResult(2, "PST", null, null, null, null));

        var (requested, saved) = await ResultSettlementWorker.SettleAsync(db, provider, new AccuracyOptions(), now, CancellationToken.None);

        Assert.Equal((2, 1), (requested, saved));
        var played = await db.MatchResults.SingleAsync(r => r.FixtureId == 1);
        Assert.Equal(("FT", 2, 1), (played.Status, played.HomeGoals, played.AwayGoals));
        Assert.Equal("PST", (await db.MatchResults.SingleAsync(r => r.FixtureId == 2)).Status);
        Assert.Equal("2-1", (await db.ForecastRequests.SingleAsync()).MatchResultScore);
    }

    [Fact]
    public async Task SettleAsync_RechecksPostponedMatch_ForMonths_ButNotEveryRun()
    {
        // 40 gün önce ertelenen maç (LookbackDays 7'yi aşsa da) tekrar sorulur; 1 saat önce kontrol edilen sorulmaz; 150 günlük vazgeçilir.
        var now = new DateTime(2026, 12, 18, 12, 0, 0);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AppDbContext(options);
        db.Forecasts.AddRange(Record(1, now.AddDays(-40)), Record(2, now.AddDays(-40)), Record(3, now.AddDays(-150)));
        db.MatchResults.AddRange(
            new MatchResult { FixtureId = 1, Status = "PST", CreatedAt = now.AddDays(-2) },
            new MatchResult { FixtureId = 2, Status = "PST", CreatedAt = now.AddHours(-1) },
            new MatchResult { FixtureId = 3, Status = "PST", CreatedAt = now.AddDays(-2) });
        await db.SaveChangesAsync();
        var provider = new FakeResultProvider(new FixtureResult(1, "NS", null, null, null, null));

        var (requested, saved) = await ResultSettlementWorker.SettleAsync(db, provider, new AccuracyOptions(), now, CancellationToken.None);

        Assert.Equal((1, 0), (requested, saved));
        var waiting = await db.MatchResults.SingleAsync(r => r.FixtureId == 1);
        Assert.Equal(("PST", now), (waiting.Status, waiting.CreatedAt));
    }

    [Fact]
    public async Task SettleAsync_FillsMissingCards_WhenTheyArriveLater()
    {
        // Skoru kaydedilmiş, kartı gelmemiş maç saatte bir, 3 gün boyunca yeniden sorulur; kart gelince aynı satır güncellenir.
        var now = new DateTime(2026, 12, 24, 12, 0, 0);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AppDbContext(options);
        db.Forecasts.AddRange(Record(1, now.AddHours(-20)), Record(2, now.AddHours(-20)), Record(3, now.AddHours(-20)), Record(4, now.AddDays(-5)));
        db.MatchResults.AddRange(
            new MatchResult { FixtureId = 1, Status = "FT", HomeGoals = 7, AwayGoals = 0, CreatedAt = now.AddHours(-18) },
            new MatchResult { FixtureId = 2, Status = "FT", HomeGoals = 1, AwayGoals = 1, CreatedAt = now.AddHours(-18) },
            new MatchResult { FixtureId = 3, Status = "FT", HomeGoals = 2, AwayGoals = 0, CreatedAt = now.AddMinutes(-30) },
            new MatchResult { FixtureId = 4, Status = "FT", HomeGoals = 2, AwayGoals = 0, CreatedAt = now.AddDays(-4) });
        await db.SaveChangesAsync();
        var provider = new FakeResultProvider(new FixtureResult(1, "FT", 7, 0, 4, 0, 1, 2), new FixtureResult(2, "FT", 1, 1, 0, 0));

        var (requested, saved) = await ResultSettlementWorker.SettleAsync(db, provider, new AccuracyOptions(), now, CancellationToken.None);

        Assert.Equal((2, 1), (requested, saved));
        Assert.Equal(new[] { 1, 2 }, provider.Requested.Order());
        var filled = await db.MatchResults.SingleAsync(r => r.FixtureId == 1);
        Assert.Equal((7, 1, 2), (filled.HomeGoals, filled.HomeYellowCards, filled.AwayYellowCards));
        var waiting = await db.MatchResults.SingleAsync(r => r.FixtureId == 2);
        Assert.Equal((1, null, now), (waiting.HomeGoals, waiting.HomeYellowCards, waiting.CreatedAt));
    }

    [Theory]
    [InlineData("FT", 1, 2)]
    [InlineData("AET", 1, 2)]
    public void ResultProvider_CountsYellowCardsFromEvents_WithoutStatistics(string status, int home, int away)
    {
        using var doc = JsonDocument.Parse($$"""
            { "fixture": { "id": 80, "status": { "short": "{{status}}" } }, "teams": { "home": { "id": 1 }, "away": { "id": 2 } },
              "score": { "fulltime": { "home": 1, "away": 1 } }, "statistics": [],
              "events": [
                { "time": { "elapsed": 10 }, "team": { "id": 1 }, "type": "Card", "detail": "Yellow Card" },
                { "time": { "elapsed": 40 }, "team": { "id": 2 }, "type": "Card", "detail": "Yellow Card" },
                { "time": { "elapsed": 90, "extra": 3 }, "team": { "id": 2 }, "type": "Card", "detail": "Yellow Card" },
                { "time": { "elapsed": 91 }, "team": { "id": 1 }, "type": "Card", "detail": "Yellow Card" },
                { "time": { "elapsed": 70 }, "team": { "id": 1 }, "type": "Card", "detail": "Red Card" } ] }
            """);

        var r = ApiFootballResultProvider.Parse(doc.RootElement);

        Assert.Equal((home, away), (r.HomeYellowCards, r.AwayYellowCards));
    }

    [Fact]
    public async Task SettleAsync_FillsResultScore_OnForecastRequests()
    {
        // İşlem kayıtlarına maç sonucu yazılır: biten maçta "ev-dep", ertelenende durum kodu, canlıda boş kalır.
        var now = new DateTime(2026, 11, 27, 12, 0, 0);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AppDbContext(options);
        db.Forecasts.AddRange(Record(1, now.AddHours(-20)), Record(2, now.AddHours(-18)), Record(3, now.AddHours(-3)));
        foreach (var (id, by) in new[] { (1, "azat"), (1, "scheduler"), (2, "guest"), (3, "pre-match") })
            db.ForecastRequests.Add(new ForecastRequest { UniqueId = Guid.CreateVersion7(), FixtureId = id, InitiatedBy = by, RequestedAt = now, MatchStartDate = now });
        await db.SaveChangesAsync();

        var provider = new FakeResultProvider(
            new FixtureResult(1, "FT", 4, 1, 2, 0),
            new FixtureResult(2, "PST", null, null, null, null),
            new FixtureResult(3, "2H", 1, 0, 1, 0));

        await ResultSettlementWorker.SettleAsync(db, provider, new AccuracyOptions(), now, CancellationToken.None);

        var scores = await db.ForecastRequests.OrderBy(x => x.UniqueNumber).Select(x => new { x.FixtureId, x.MatchResultScore }).ToListAsync();
        Assert.All(scores.Where(x => x.FixtureId == 1), x => Assert.Equal("4-1", x.MatchResultScore));
        Assert.Equal("PST", scores.Single(x => x.FixtureId == 2).MatchResultScore);
        Assert.Null(scores.Single(x => x.FixtureId == 3).MatchResultScore);
    }

    [Fact]
    public void ResultProvider_ParsesRegularTimeScore_NotExtraTime()
    {
        using var doc = JsonDocument.Parse("""
            { "fixture": { "id": 77, "status": { "short": "AET" } },
              "goals": { "home": 2, "away": 1 },
              "score": { "halftime": { "home": 0, "away": 1 }, "fulltime": { "home": 1, "away": 1 }, "extratime": { "home": 1, "away": 0 } } }
            """);

        var r = ApiFootballResultProvider.Parse(doc.RootElement);

        Assert.Equal(new FixtureResult(77, "AET", 1, 1, 0, 1), r);
    }

    [Fact]
    public void ResultProvider_ReadsYellowCardsFromStatistics_ForRegularTimeMatches()
    {
        using var doc = JsonDocument.Parse("""
            { "fixture": { "id": 78, "status": { "short": "FT" } },
              "teams": { "home": { "id": 10 }, "away": { "id": 20 } },
              "score": { "halftime": { "home": 1, "away": 0 }, "fulltime": { "home": 2, "away": 1 } },
              "statistics": [
                { "team": { "id": 20 }, "statistics": [ { "type": "Fouls", "value": 14 }, { "type": "Yellow Cards", "value": 3 } ] },
                { "team": { "id": 10 }, "statistics": [ { "type": "Yellow Cards", "value": null } ] } ] }
            """);

        var r = ApiFootballResultProvider.Parse(doc.RootElement);

        Assert.Equal((0, 3), (r.HomeYellowCards, r.AwayYellowCards)); // null değer = kart yok
    }

    [Fact]
    public void ResultProvider_LeavesYellowCardsNull_WithoutStatistics()
    {
        using var doc = JsonDocument.Parse("""
            { "fixture": { "id": 79, "status": { "short": "FT" } }, "teams": { "home": { "id": 1 }, "away": { "id": 2 } },
              "score": { "fulltime": { "home": 0, "away": 0 } }, "statistics": [] }
            """);

        var r = ApiFootballResultProvider.Parse(doc.RootElement);

        Assert.Null(r.HomeYellowCards);
        Assert.Null(r.AwayYellowCards);
    }

    // ---------- Endpoint ----------

    [Theory]
    [InlineData(RoleNames.User)]
    [InlineData(RoleNames.Guest)]
    public async Task Report_IsForbidden_WithoutPermission(string role)
    {
        var client = factory.WithTestJwt().CreateClientFor(2, [role]);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/accuracy")).StatusCode);
    }

    [Fact]
    public async Task Report_ReturnsEvaluatedMatches_ForPermittedUser()
    {
        var testFactory = factory.WithTestJwt();
        var kickoff = DateTime.Now.AddDays(-1);
        using (var scope = testFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var f = Forecast(42, (55, 25, 20), "Ready", ("Match Winner", "Home", 55));
            db.Forecasts.Add(new ForecastRecord
            {
                FixtureId = 42, Kickoff = kickoff, League = "Süper Lig", HomeTeam = "A", AwayTeam = "B",
                GeneratedAt = kickoff.AddHours(-2), ResultJson = f.ResultJson, CreatedAt = kickoff
            });
            db.MatchResults.Add(Result(42, 3, 0, 1, 0));
            await db.SaveChangesAsync();
        }

        var client = testFactory.CreateClientFor(3, [RoleNames.User], PermissionKeys.AccuracyView);
        var report = (await client.GetFromJsonAsync<AccuracyReportResponse>("/api/accuracy?days=7"))!;

        Assert.Equal((1, 1, 100.0), (report.Totals.Evaluated, report.Totals.ResultHits, report.Totals.ResultAccuracy));
        Assert.Equal("3-0", Assert.Single(report.Recent).Score);
    }

    // Giriş ekranı: seçilmiş tahmini olmayan (hepsi %50 altı) en yeni maç atlanır, sonraki gösterilir.
    [Fact]
    public void ShowcaseCandidate_SkipsMatchesWithoutPicks()
    {
        var recent = new List<AccuracyMatchResponse>
        {
            new(3, Kickoff, "Süper Lig", "A", "B", "1-0", "0-0", "Home", 45, true, 0, 0, false),
            new(2, Kickoff.AddHours(-1), "Copa del Rey", "Zaragoza", "Barcelona", "0-3", "0-3", "Away", 84, true, 10, 9, true),
        };

        Assert.Equal(2, AccuracySummaryController.ShowcaseCandidate(recent)?.FixtureId);
        Assert.Null(AccuracySummaryController.ShowcaseCandidate([]));
    }

    [Fact]
    public void Build_IgnoresPicksBelowFiftyPercent_InTotalsAndCalibration()
    {
        // 2-1: KG Var (%45) tutardı ama %50'nin altında olduğu için hiçbir hesaba girmez; Ev (%60) girer.
        var forecasts = new List<AccuracyForecast> { Forecast(1, (60, 25, 15), absences: null, ("Match Winner", "Home", 60), ("Both Teams Score", "Yes", 45)) };
        var results = new Dictionary<int, MatchResult> { [1] = Result(1, 2, 1) };

        var report = AccuracyReportBuilder.Build(forecasts, results, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        Assert.Equal((1, 1, 0), (report.Totals.Picks, report.Totals.PickHits, report.Totals.UnsettledPicks));
        Assert.DoesNotContain(report.Calibration, b => b.From < 50);
        Assert.Equal("Match Winner", Assert.Single(report.Markets).Market);
    }

    // ---------- yardımcılar ----------

    // Ölçüm: tahmin türüne göre Brier, model / piyasa / harman karşılaştırması ve sürüme göre isabet.
    [Fact]
    public void Build_ReportsMarketBrier_SourceComparison_AndVersions()
    {
        static AccuracyForecast WithMarket(int id, string? version, int over25Model, int over25Market, params (string Market, string Selection, int Confidence)[] picks)
        {
            var json = JsonSerializer.Serialize(new
            {
                outcomes = new { home = 50, draw = 30, away = 20 },
                predictions = picks.Select((p, i) => new { rank = i + 1, market = p.Market, selection = p.Selection, confidence = p.Confidence }),
                market = new
                {
                    lines = new[]
                    {
                        new { key = "home", model = 50, market = 60, blended = 55 },
                        new { key = "draw", model = 30, market = 25, blended = 28 },
                        new { key = "away", model = 20, market = 15, blended = 17 },
                        new { key = "over25", model = over25Model, market = over25Market, blended = (over25Model + over25Market) / 2 }
                    }
                },
                version
            });

            return new AccuracyForecast(id, Kickoff.AddHours(id), "Süper Lig", $"Ev{id}", $"Dep{id}", Kickoff.AddHours(id - 3), json);
        }

        var forecasts = new List<AccuracyForecast>
        {
            WithMarket(1, null, 40, 60, ("Goals Over/Under", "Over 2.5", 80)),   // 2-1: 3 gol, tuttu
            WithMarket(2, "v2+cal", 70, 50, ("Goals Over/Under", "Over 2.5", 60)) // 1-0: tutmadı
        };
        var results = new Dictionary<int, MatchResult> { [1] = Result(1, 2, 1), [2] = Result(2, 1, 0) };

        var report = AccuracyReportBuilder.Build(forecasts, results, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        // (0,8 − 1)² = 0,04 ve (0,6 − 0)² = 0,36 => ortalama 0,2
        Assert.Equal(0.2, report.Markets.Single().Brier);
        var over = report.Sources!.Single(x => x.Key == "over25");
        Assert.Equal(2, over.Matches);
        Assert.Equal(Math.Round(((0.4 - 1) * (0.4 - 1) + 0.7 * 0.7) / 2, 3), over.Model);  // 0,425
        Assert.Equal(Math.Round(((0.6 - 1) * (0.6 - 1) + 0.5 * 0.5) / 2, 3), over.Market); // 0,205
        Assert.Contains(report.Sources!, x => x.Key == "result");
        Assert.Equal(["legacy", "v2+cal"], report.Versions!.Select(v => v.Version).Order());
    }

    // Öne çıkan tahmin listenin ilkidir; sonucu belirlenemiyorsa ya da adı kayıtlı değilse boş kalır.
    [Theory]
    [InlineData("""[{"label":{"tr":"2,5 gol üstü","en":"Over 2.5"},"market":"Goals Over/Under","selection":"Over 2.5","confidence":68},{"label":{"tr":"x","en":"x"},"market":"Match Winner","selection":"Away","confidence":60}]""", true)]
    [InlineData("""[{"label":{"tr":"3,5 gol üstü","en":"Over 3.5"},"market":"Goals Over/Under","selection":"Over 3.5","confidence":68}]""", false)]
    [InlineData("""[{"label":{"tr":"?","en":"?"},"market":"Unknown","selection":"Over 3.5","confidence":68}]""", null)]
    [InlineData("""[{"market":"Goals Over/Under","selection":"Over 2.5","confidence":68}]""", null)]
    [InlineData("[]", null)]
    public void Recent_TopPick_IsFirstPredictionWithItsResult(string predictions, bool? hit)
    {
        var json = $$"""{"outcomes":{"home":50,"draw":25,"away":25},"predictions":{{predictions}}}""";
        var forecast = new AccuracyForecast(1, Kickoff, "Süper Lig", "A", "B", Kickoff.AddHours(-2), json);

        var report = AccuracyReportBuilder.Build([forecast], new Dictionary<int, MatchResult> { [1] = Result(1, 2, 1) }, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        var top = Assert.Single(report.Recent).TopPick;
        Assert.Equal(hit, top?.Hit);
        Assert.Equal(hit is null ? null : 68, top?.Confidence);
    }

    private static MatchResult Result(int id, int home, int away, int? htHome = null, int? htAway = null) => new()
    {
        FixtureId = id, Status = "FT", HomeGoals = home, AwayGoals = away, HalfTimeHomeGoals = htHome, HalfTimeAwayGoals = htAway
    };

    // ForecastStore'un yazdığı biçim (camelCase JSON); rapor yalnızca outcomes / predictions / absences.state okur.
    private static AccuracyForecast Forecast(int id, (int Home, int Draw, int Away) outcomes, string? absences,
        params (string Market, string Selection, int Confidence)[] picks) =>
        Forecast(id, outcomes, absences, false, picks);

    private static AccuracyForecast Forecast(int id, (int Home, int Draw, int Away) outcomes, string? absences, bool generatedAfterKickoff,
        params (string Market, string Selection, int Confidence)[] picks)
    {
        var json = JsonSerializer.Serialize(new
        {
            outcomes = new { home = outcomes.Home, draw = outcomes.Draw, away = outcomes.Away, bttsYes = 50 },
            predictions = picks.Select((p, i) => new { rank = i + 1, market = p.Market, selection = p.Selection, confidence = p.Confidence }),
            absences = absences is null ? null : new { state = absences }
        });
        var kickoff = Kickoff.AddHours(id);

        return new AccuracyForecast(id, kickoff, "Süper Lig", $"Ev{id}", $"Dep{id}",
            generatedAfterKickoff ? kickoff.AddMinutes(30) : kickoff.AddHours(-3), json);
    }

    private static ForecastRecord Record(int fixtureId, DateTime kickoff) => new()
    {
        FixtureId = fixtureId, Kickoff = kickoff, GeneratedAt = kickoff.AddHours(-2), ResultJson = "{}", CreatedAt = kickoff
    };

    private sealed class FakeResultProvider(params FixtureResult[] results) : IMatchResultProvider
    {
        public List<int> Requested { get; } = [];

        public Task<IReadOnlyList<FixtureResult>> GetResultsAsync(IReadOnlyCollection<int> fixtureIds, CancellationToken cancellationToken)
        {
            Requested.AddRange(fixtureIds);

            return Task.FromResult<IReadOnlyList<FixtureResult>>(results.Where(r => fixtureIds.Contains(r.FixtureId)).ToList());
        }
    }
}
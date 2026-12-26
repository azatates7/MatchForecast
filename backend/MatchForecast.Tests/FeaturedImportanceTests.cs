using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MatchForecast.Api.Controllers;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Seed;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace MatchForecast.Tests;

// Ana sayfa öne çıkan maçlar: araştırmadaki küresel ilgi puanı belirler; puanı olmayan maç yalnızca lige göre sıralanır.
public class FeaturedImportanceTests
{
    private static MatchSummary Match(string league, string country) =>
        new(1, DateTimeOffset.Now, league, country, "Home", "Away", "NS");

    // Özet: listenin ilk tahmini ve favoriyle uyumlu en olası skor (tek başına en olası 1-1 olsa da); tahmin ya da skor yoksa null (eski kayıt).
    [Fact]
    public void Outcome_CarriesTopPickAndLikelyScore()
    {
        var label = new LocalizedText("2,5 gol üstü", "Over 2.5 goals");
        var forecast = new ForecastResult(Match("Serie A", "Italy"), LocalizedText.Empty,
            new OutcomeProbabilities(50, 28, 22, 55, null, null, null) { LikelyScores = [new ScoreChance(1, 1, 13), new ScoreChance(2, 1, 9)] },
            [], [new Prediction(1, label, "Goals Over/Under", "Over 2.5", 72, LocalizedText.Empty)], DateTimeOffset.Now);

        var outcome = FeaturedImportance.Outcome(7, forecast);
        var empty = FeaturedImportance.Outcome(7, forecast with { Predictions = [], Outcomes = forecast.Outcomes with { LikelyScores = null } });

        Assert.Equal(new FeaturedPick(label, 72), outcome.TopPick);
        Assert.Equal("2-1", outcome.LikelyScore);
        Assert.Null(empty.TopPick);
        Assert.Null(empty.LikelyScore);
    }

    [Fact]
    public void GlobalInterest_DecidesOrder_RegardlessOfLeague()
    {
        var tottenhamArsenal = FeaturedImportance.Score(Match("Premier League", "England"), 85);
        var newcastleSunderland = FeaturedImportance.Score(Match("Premier League", "England"), 72);
        var milanParma = FeaturedImportance.Score(Match("Serie A", "Italy"), 55);
        var erzurumKocaeli = FeaturedImportance.Score(Match("Süper Lig", "Turkey"), 15);

        Assert.True(tottenhamArsenal > newcastleSunderland && newcastleSunderland > milanParma && milanParma > erzurumKocaeli);
    }

    [Fact]
    public void ResearchedMatch_OutranksUnresearchedOne()
    {
        var researchedSmall = FeaturedImportance.Score(Match("Süper Lig", "Turkey"), 5);
        var unresearchedBigLeague = FeaturedImportance.Score(Match("Premier League", "England"), null);

        // Premier League PopularLeagues'te 5. sırada (Hollanda ve milli takım turnuvaları önde): 30 - 2 × 5 = 20.
        Assert.Equal(20, unresearchedBigLeague);
        Assert.True(researchedSmall > unresearchedBigLeague);
    }

    [Fact]
    public void NoInterest_UnknownLeague_ScoresZero() =>
        Assert.Equal(0, FeaturedImportance.Score(Match("Premier League", "Armenia"), null));

    [Theory]
    [InlineData("85", 85)]
    [InlineData("\"72\"", 72)]
    [InlineData("64.6", 65)]
    [InlineData("140", 100)]
    [InlineData("-3", 0)]
    [InlineData("null", null)]
    [InlineData("\"yüksek\"", null)]
    public void Interest_ParsesAndClamps(string json, int? expected)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(expected, GeminiAbsenceResearcher.Interest(doc.RootElement));
    }
}

public class AccuracySummaryRecentTests
{
    [Fact]
    public void Summarize_ReturnsFirstPageOfEvaluatedMatches_EvenWithFewPicks()
    {
        var recent = Enumerable.Range(1, 15).Select(i => new AccuracyMatchResponse(i, DateTime.Now.AddHours(-i), "Süper Lig",
            "A", "B", "1-0", "0-0", "Home", 55, true, 5, 4, false)).ToList();
        var report = new AccuracyReportResponse(new DateOnly(2026, 11, 7), new DateOnly(2026, 12, 6),
            new AccuracyTotalsResponse(15, 15, 0, 0, 0, 10, 66.7, 0.2, 10, 8, 80, 60, 0), [], [], [], recent);

        var summary = AccuracySummaryController.Summarize(report);

        Assert.Null(summary.PickHitRate); // 10 < MinPicks
        Assert.Equal(Enumerable.Range(1, AccuracySummaryController.RecentCount), summary.Recent.Select(m => m.FixtureId));
        Assert.Equal(AccuracySummaryController.Cursor(recent[AccuracySummaryController.RecentCount - 1]), summary.RecentNext);
        Assert.Equal(AccuracySummaryController.GuestRecentCount, AccuracySummaryController.Page(recent, null, AccuracySummaryController.GuestRecentCount).Items.Count);
    }

    // 25 maç: her saatte iki maç (aynı başlama saati), en yeni önce; fikstür numarası azalan.
    private static List<AccuracyMatchResponse> Matches(int count)
    {
        var start = new DateTime(2026, 12, 13, 22, 0, 0);

        return Enumerable.Range(0, count)
            .Select(i => new AccuracyMatchResponse(1000 - i, start.AddHours(-(i / 2)), "Süper Lig", "A", "B", "1-0", null, "Home", 55, true, 5, 4, false))
            .ToList();
    }

    [Fact]
    public void Page_WalksTheListByCursor_WithoutGapsOrRepeats_EvenWithSameKickoff()
    {
        var all = Matches(25);
        var seen = new List<int>();
        string? cursor = null;
        do
        {
            var page = AccuracySummaryController.Page(all, cursor is null ? null : AccuracySummaryController.ParseCursor(cursor));
            seen.AddRange(page.Items.Select(m => m.FixtureId));
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        Assert.Equal(all.Select(m => m.FixtureId), seen);
    }

    [Fact]
    public void Page_StaysInPlace_WhenNewMatchesArriveOrRowsAreDeleted()
    {
        var all = Matches(25);
        var first = AccuracySummaryController.Page(all, null);
        var cursor = AccuracySummaryController.ParseCursor(first.NextCursor!);

        // Kullanıcı 1. sayfadayken en üste 3 yeni maç geldi, 1. sayfadan bir satır ve imlecin satırı silindi.
        var changed = Enumerable.Range(1, 3)
            .Select(i => all[0] with { FixtureId = 2000 + i, Kickoff = all[0].Kickoff.AddHours(i) })
            .Concat(all.Where(m => m.FixtureId != all[3].FixtureId && m.FixtureId != all[AccuracySummaryController.RecentCount - 1].FixtureId))
            .OrderByDescending(m => m.Kickoff).ThenByDescending(m => m.FixtureId)
            .ToList();
        var second = AccuracySummaryController.Page(changed, cursor);

        // 2. Sayfa, değişiklik olmasaydı nasıl olacaksa öyle: 6. maçtan başlar, tekrar ve atlama yok.
        Assert.Equal(all.Skip(AccuracySummaryController.RecentCount).Take(AccuracySummaryController.RecentCount).Select(m => m.FixtureId), second.Items.Select(m => m.FixtureId));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1_2_3")]
    [InlineData("-5_1")]
    [InlineData("639000000000000000_x")]
    public void ParseCursor_RejectsMalformedValues(string cursor) =>
        Assert.Null(AccuracySummaryController.ParseCursor(cursor));
}

// Misafirin ana sayfası 10, üyeninki 5 maçla açılır; ikisi de aynı önbellekteki listeden kesilir.
public class AccuracySummaryPageSizeTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Theory]
    [InlineData(RoleNames.Guest, AccuracySummaryController.GuestRecentCount)]
    [InlineData(RoleNames.User, AccuracySummaryController.RecentCount)]
    public async Task Summary_AndNextPage_UseTheRolesPageSize(string role, int size)
    {
        var app = factory.WithTestJwt();
        var recent = Enumerable.Range(1, 25).Select(i => new AccuracyMatchResponse(i, new DateTime(2026, 12, 20).AddHours(-i), "Süper Lig",
            "A", "B", "1-0", "0-0", "Home", 55, true, 5, 4, false)).ToList();
        var first = AccuracySummaryController.Page(recent, null);
        var cache = app.Services.GetRequiredService<IRedisCacheService>();
        await cache.SetAsync(CacheKeys.HomeAccuracyRecent, recent);
        await cache.SetAsync(CacheKeys.HomeAccuracy, new AccuracySummaryResponse(30, 0, null, [], first.Items, RecentNext: first.NextCursor));

        var client = app.CreateClient();
        var token = app.Services.GetRequiredService<JwtTokenService>().CreateAccessToken(1, "test", [role]);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        var summary = (await client.GetFromJsonAsync<AccuracySummaryResponse>("/api/accuracy/summary"))!;
        var next = (await client.GetFromJsonAsync<AccuracyRecentPage>($"/api/accuracy/summary/recent?before={summary.RecentNext}"))!;

        Assert.Equal(Enumerable.Range(1, size), summary.Recent.Select(m => m.FixtureId));
        Assert.Equal(Enumerable.Range(size + 1, size), next.Items.Select(m => m.FixtureId));
    }
}

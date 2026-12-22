using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;
using MatchForecast.Common.Enums;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Persistence;

namespace MatchForecast.Tests;

// Tahminler maç başına tek satır olarak saklanır; yeniden üretilince satır güncellenir.
public class ForecastStoreTests
{
    private readonly AppDbContext _db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options);

    private ForecastStore CreateStore(string provider = "Ollama") => new(
        _db,
        Options.Create(new AiOptions { Provider = provider, Ollama = new OllamaOptions { Model = "qwen3:8b" } }));

    private static ForecastResult Forecast(int fixtureId, string summary, DateTimeOffset generatedAt) => new(
        new MatchSummary(fixtureId, new DateTimeOffset(2026, 11, 4, 19, 0, 0, TimeSpan.FromHours(3)), "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", "NS"),
        new LocalizedText(summary, summary),
        new OutcomeProbabilities(50, 25, 25, 55, null, null, null),
        [],
        [],
        generatedAt);

    [Fact]
    public async Task SaveAsync_InsertsThenUpdates_SingleRowPerFixture()
    {
        var store = CreateStore();
        var firstAt = new DateTimeOffset(2026, 11, 4, 10, 0, 0, TimeSpan.FromHours(3));

        await store.SaveAsync(Forecast(42, "ilk", firstAt), CancellationToken.None);
        await store.SaveAsync(Forecast(42, "ikinci", firstAt.AddHours(1)), CancellationToken.None);

        var record = Assert.Single(await _db.Forecasts.ToListAsync());
        Assert.Equal(42, record.FixtureId);
        Assert.Equal("Galatasaray", record.HomeTeam);
        Assert.Equal(new DateTime(2026, 11, 4, 19, 0, 0), record.Kickoff); // İstanbul saati
        Assert.Equal(new DateTime(2026, 11, 4, 11, 0, 0), record.GeneratedAt);
        Assert.NotNull(record.UpdatedAt);

        var saved = JsonSerializer.Deserialize<ForecastResult>(record.ResultJson, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal("ikinci", saved!.Summary.Tr);
    }

    [Fact]
    public async Task SaveAsync_AddsRequestRowPerGeneration_WithKickoffAndInitiator()
    {
        // Tahmin satırı maç başına tek; işlem satırı her üretimde bir tane (toplu işte her maç ayrı satır).
        var store = CreateStore();
        var at = new DateTimeOffset(2026, 11, 4, 10, 0, 0, TimeSpan.FromHours(3));

        await store.SaveAsync(Forecast(42, "ilk", at), new ForecastRequestInfo(Guid.CreateVersion7(), "azat", at), CancellationToken.None);
        await store.SaveAsync(Forecast(42, "ikinci", at.AddHours(1)), new ForecastRequestInfo(Guid.CreateVersion7(), "scheduler", at.AddHours(1)), CancellationToken.None);
        await store.SaveAsync(Forecast(43, "x", at), null, CancellationToken.None); // İşlem bilgisi yok: satır yazılmaz

        Assert.Equal(2, await _db.Forecasts.CountAsync());
        var rows = await _db.ForecastRequests.OrderBy(x => x.RequestedAt).ToListAsync();
        Assert.Equal(new[] { "azat", "scheduler" }, rows.Select(x => x.InitiatedBy));
        Assert.All(rows, x => Assert.Equal(42, x.FixtureId));
        Assert.All(rows, x => Assert.Equal(new DateTime(2026, 11, 4, 19, 0, 0), x.MatchStartDate));
        Assert.Equal(new DateTime(2026, 11, 4, 10, 0, 0), rows[0].RequestedAt);
    }

    [Fact]
    public async Task SaveViewAsync_AddsViewRow_AndKeepsGeneratedKind()
    {
        var store = CreateStore();
        var at = new DateTimeOffset(2026, 11, 4, 10, 0, 0, TimeSpan.FromHours(3));
        await store.SaveAsync(Forecast(42, "ilk", at), ForecastRequestInfo.New("azat"), CancellationToken.None);

        await store.SaveViewAsync(new ForecastView(42, new DateTimeOffset(2026, 11, 4, 19, 0, 0, TimeSpan.FromHours(3))),
            ForecastRequestInfo.New("guest"), CancellationToken.None);

        var rows = await _db.ForecastRequests.OrderBy(x => x.UniqueNumber).ToListAsync();
        Assert.Equal(new[] { (ForecastRequestKind.Generated, "azat"), (ForecastRequestKind.View, "guest") }, rows.Select(x => (x.Kind, x.InitiatedBy)));
        Assert.All(rows, x => Assert.Equal(new DateTime(2026, 11, 4, 19, 0, 0), x.MatchStartDate));
        Assert.Equal(1, await _db.Forecasts.CountAsync());
    }

    [Fact]
    public async Task SaveAsync_RefreshKind_OverwritesForecast_WithoutCountingAsNewGeneration()
    {
        var store = CreateStore();
        var at = new DateTimeOffset(2026, 11, 4, 10, 0, 0, TimeSpan.FromHours(3));
        await store.SaveAsync(Forecast(42, "gece", at), ForecastRequestInfo.New("scheduler"), CancellationToken.None);

        // Maç öncesi yenileme: tahmin ezilir, işlem kaydı Refresh türünde yazılır (Generated sayısı artmaz).
        await store.SaveAsync(Forecast(42, "resmi 11", at.AddHours(8)), ForecastRequestInfo.New("pre-match", ForecastRequestKind.Refresh), CancellationToken.None);

        Assert.Equal(1, await _db.Forecasts.CountAsync());
        Assert.Contains("resmi 11", (await _db.Forecasts.SingleAsync()).ResultJson);
        Assert.Equal(1, await _db.ForecastRequests.CountAsync(x => x.Kind == ForecastRequestKind.Generated));
        Assert.Equal(1, await _db.ForecastRequests.CountAsync(x => x.Kind == ForecastRequestKind.Refresh));
    }

    // Maç 19.00'da başlıyor: canlıda üretilen tahmin maç öncesi kaydı ezmez, ikinci yarı analizi kayda eklenir, işlem satırı yine yazılır.
    [Fact]
    public async Task SaveAsync_AfterKickoff_KeepsPreMatchForecast()
    {
        var store = CreateStore();
        var at = new DateTimeOffset(2026, 11, 4, 18, 0, 0, TimeSpan.FromHours(3));
        var secondHalf = new SecondHalfForecast(at.AddHours(2), 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, [], 0, 0, 0, 0, 0, 0, 0, 0, 0, new LocalizedText("2Y", "2H"), null);
        await store.SaveAsync(Forecast(42, "maç öncesi", at), CancellationToken.None);

        await store.SaveAsync(Forecast(42, "canlı", at.AddMinutes(70)), ForecastRequestInfo.New("azat"), CancellationToken.None);
        await store.SaveAsync(Forecast(42, "canlı", at.AddMinutes(70)) with { SecondHalf = secondHalf }, CancellationToken.None);

        var saved = await store.GetSavedAsync(42, CancellationToken.None);
        Assert.Equal("maç öncesi", saved!.Summary.Tr);
        Assert.Equal(1, saved.SecondHalf!.HalftimeHome);
        Assert.Equal(at.DateTime, (await _db.Forecasts.SingleAsync()).GeneratedAt);
        Assert.Equal(1, await _db.ForecastRequests.CountAsync());
    }

    // Maç öncesi kayıt yoksa canlıda üretilen tahmin saklanır ve yenisiyle güncellenir.
    [Fact]
    public async Task SaveAsync_AfterKickoff_WithoutPreMatchForecast_SavesTheLatest()
    {
        var store = CreateStore();
        var at = new DateTimeOffset(2026, 11, 4, 19, 10, 0, TimeSpan.FromHours(3));

        await store.SaveAsync(Forecast(42, "ilk", at), CancellationToken.None);
        await store.SaveAsync(Forecast(42, "ikinci", at.AddMinutes(10)), CancellationToken.None);

        Assert.Equal("ikinci", (await store.GetSavedAsync(42, CancellationToken.None))!.Summary.Tr);
    }

    [Fact]
    public async Task GetSavedAsync_ReturnsStoredForecast_OrNull()
    {
        var store = CreateStore();
        var at = new DateTimeOffset(2026, 11, 4, 10, 0, 0, TimeSpan.FromHours(3));
        await store.SaveAsync(Forecast(42, "kayıtlı", at), null, CancellationToken.None);

        var saved = await store.GetSavedAsync(42, CancellationToken.None);

        Assert.Equal(42, saved!.Match.Id);
        Assert.Equal(at, saved.GeneratedAt);
        Assert.Null(await store.GetSavedAsync(43, CancellationToken.None));
    }

    [Fact]
    public async Task RetentionCleanup_DeletesRowsOlderThanLimit()
    {
        var now = new DateTime(2026, 12, 2, 12, 0, 0);
        foreach (var days in new[] { 31, 30, 29, 1 })
            _db.ForecastRequests.Add(new ForecastRequest { UniqueId = Guid.CreateVersion7(), FixtureId = days, InitiatedBy = "x", RequestedAt = now.AddDays(-days).AddMinutes(1), MatchStartDate = now });
        await _db.SaveChangesAsync();

        var deleted = await ForecastRequestRetentionWorker.CleanupAsync(_db, now.AddDays(-30), CancellationToken.None);

        Assert.Equal(1, deleted); // 31 gün önceki; 30 günü doldurmamışlar kalır
        Assert.Equal(new[] { 1, 29, 30 }, (await _db.ForecastRequests.ToListAsync()).Select(x => x.FixtureId).OrderBy(x => x));
    }

    [Fact]
    public async Task SaveAsync_FillsResultScore_WhenMatchAlreadySettled()
    {
        _db.MatchResults.Add(new MatchForecast.Data.Entity.MatchResult { FixtureId = 5, Status = "FT", HomeGoals = 4, AwayGoals = 1, CreatedAt = DateTime.Now });
        await _db.SaveChangesAsync();

        await CreateStore().SaveAsync(Forecast(5, "x", DateTimeOffset.Now), ForecastRequestInfo.New(null), CancellationToken.None);

        var row = Assert.Single(await _db.ForecastRequests.ToListAsync());
        Assert.Equal("4-1", row.MatchResultScore);
        Assert.Equal("system", row.InitiatedBy);
    }

    [Fact]
    public async Task SaveAsync_StoresProviderAndModel()
    {
        await CreateStore("Ollama").SaveAsync(Forecast(1, "x", DateTimeOffset.Now), CancellationToken.None);

        var record = Assert.Single(await _db.Forecasts.ToListAsync());
        Assert.Equal("Ollama", record.AiProvider);
        Assert.Equal("qwen3:8b", record.AiModel);
    }
}
using MatchForecast.Api.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Options;

namespace MatchForecast.Tests;

// Tek maç önbelleği: maç öncesi kopya başlama saatinden sonra dönmemeli; canlıda kısa, bitmişte normal süre.
public class MatchCacheTtlTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 13, 0, 0, TimeSpan.FromHours(3));

    private static ApiFootballOddsProvider Provider() =>
        new(new HttpClient(), Mock.Of<IRedisCacheService>(), Options.Create(new OddsProviderOptions { CacheMinutes = 30 }),
            NullLogger<ApiFootballOddsProvider>.Instance);

    private static MatchSummary Match(string status, DateTimeOffset kickoff) =>
        new(1, kickoff, "Liga 1", "Indonesia", "PSIM", "Persikad", status);

    [Theory]
    [InlineData("NS", 120, 30)]   // Uzak maç: normal süre
    [InlineData("NS", 10, 10)]    // Başlamaya 10 dk: başlama saatine kadar
    [InlineData("NS", -30, 1)]    // Başlama saati geçti, hâlâ NS: 1 dk
    [InlineData("2H", -70, 1)]    // canlı: 1 dk
    [InlineData("FT", -120, 30)]  // bitti: normal süre
    [InlineData("PST", -120, 1)]  // Ertelendi: yeni tarih / durum gecikmeden görünsün, 1 dk
    public void MatchCacheTtl_FollowsMatchState(string status, int minutesToKickoff, int expectedMinutes)
    {
        var ttl = Provider().MatchCacheTtl(Match(status, Now.AddMinutes(minutesToKickoff)), Now);

        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), ttl);
    }
}
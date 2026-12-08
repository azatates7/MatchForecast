using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Teknik direktör: resmi 11'deki ad (maça özel) önceliklidir; kayıt yalnızca kısaltmayı aynı soyadla açar.
public class CoachLineupsTests
{
    private static readonly MatchSummary Match = new(1, DateTimeOffset.Now, "Süper Lig", "Turkey", "Kasımpaşa", "Göztepe", "FT");

    private static TeamLineup Lineup(string team, string? coach) => new(team, "4-2-3-1", [], TeamLineup.Official, coach);

    [Fact]
    public void FromLineups_MatchesByTeamName_ThenByApiOrder()
    {
        var byName = CoachLineups.FromLineups(Match, [Lineup("Göztepe", "Stanimir Stoilov"), Lineup("Kasımpaşa", "Alfred Schreuder")]);
        Assert.Equal(("Alfred Schreuder", "Stanimir Stoilov"), (byName.Home, byName.Away));

        var byOrder = CoachLineups.FromLineups(Match, [Lineup("Kasimpasa", "Alfred Schreuder"), Lineup("Goztepe", " ")]);
        Assert.Equal(("Alfred Schreuder", (string?)null), (byOrder.Home, byOrder.Away));

        Assert.Equal(new MatchCoaches(null, null), CoachLineups.FromLineups(Match, null));
    }

    [Theory]
    [InlineData("A. Schreuder", "Alfred Schreuder", "Alfred Schreuder")]   // kısaltma, kayıt aynı kişi: tam ad
    [InlineData("A. Schreuder", "Emre Belozoglu", "A. Schreuder")]         // kayıt eski hoca: resmi 11 kalır
    [InlineData(null, "Emre Belozoglu", "Emre Belozoglu")]                 // resmi 11 yok: kayıt
    [InlineData("A. Schreuder", null, "A. Schreuder")]
    public void Prefer_KeepsLineupCoach_UnlessRegisteredExpandsSameSurname(string? lineup, string? registered, string? expected) =>
        Assert.Equal(expected, CoachLineups.Prefer(lineup, registered));

    [Fact]
    public void ForTeam_MatchesOnlyByName()
    {
        IReadOnlyList<TeamLineup> last = [Lineup("Kayserispor", "Sinan Kaloğlu"), Lineup("Fenerbahçe", "Emre Belözoğlu")];

        Assert.Equal("Emre Belözoğlu", CoachLineups.ForTeam(last, "Fenerbahçe"));
        Assert.Null(CoachLineups.ForTeam(last, "Fenerbahce")); // ad tutmazsa sıraya güvenilmez
        Assert.Null(CoachLineups.ForTeam([], "Fenerbahçe"));
    }
}
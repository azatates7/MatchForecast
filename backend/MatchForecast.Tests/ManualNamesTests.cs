using MatchForecast.Api.Services;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.Links;
using Microsoft.AspNetCore.Mvc.Testing;

namespace MatchForecast.Tests;

// Elle düzeltilen adlar (Data/manual-names.json): Transfermarkt'ta farklı adlı kulüp.
public class ManualNamesTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Theory]
    [InlineData(0, "Amed", 12382)]
    [InlineData(0, "Amedspor", 12382)]
    [InlineData(0, "Galatasaray", null)]
    public void FindTeam_MatchesByNormalizedName(int apiId, string name, int? expected)
    {
        Assert.Equal(expected, ManualNames.FindTeam(apiId, name)?.TransfermarktId);
    }

    [Fact]
    public void CoachProfileUrl_UsesTrainerPath()
    {
        Assert.Equal("https://www.transfermarkt.com.tr/burak-yilmaz/profil/trainer/123",
            TransfermarktLinks.ProfileUrl(TransfermarktLinkKinds.Coach, 123, "Burak Yılmaz", "tr"));
    }

    [Fact]
    public async Task Redirect_UsesManualTeam_AndSearchesCoachByName()
    {
        var client = factory.WithTestJwt().CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var team = await client.GetAsync("/api/links/transfermarkt/team/0?name=Amed&lang=tr");
        var coach = await client.GetAsync("/api/links/transfermarkt/coach/0?name=Burak%20Y%C4%B1lmaz&lang=tr");

        Assert.Equal("https://www.transfermarkt.com.tr/amed-sk/startseite/verein/12382", team.Headers.Location!.AbsoluteUri);
        Assert.Equal("https://www.transfermarkt.com.tr/schnellsuche/ergebnis/schnellsuche?query=Burak%20Y%C4%B1lmaz", coach.Headers.Location!.AbsoluteUri);
    }
}
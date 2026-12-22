using System.Net;
using MatchForecast.Infrastructure.Links;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace MatchForecast.Tests;

// Transfermarkt bağlantı adresleri ve reep CSV içe aktarma ayrıştırması.
public class TransfermarktLinksTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0);

    [Theory]
    [InlineData("Barış Alper Yılmaz", "baris-alper-yilmaz")]
    [InlineData("Aurèle Amenda", "aurele-amenda")]
    [InlineData("Brighton & Hove Albion", "brighton-hove-albion")]
    [InlineData("  ", "-")]
    [InlineData(null, "-")]
    public void Slug_IsAsciiLowercaseWithHyphens(string? name, string expected) =>
        Assert.Equal(expected, TransfermarktLinks.Slug(name));

    [Fact]
    public void ProfileAndSearchUrls_UseLanguageHost()
    {
        Assert.Equal("https://www.transfermarkt.com.tr/mauro-icardi/profil/spieler/68863",
            TransfermarktLinks.ProfileUrl(TransfermarktLinkKinds.Player, 68863, "Mauro Icardi", "tr"));
        Assert.Equal("https://www.transfermarkt.com/galatasaray/startseite/verein/141",
            TransfermarktLinks.ProfileUrl(TransfermarktLinkKinds.Team, 141, "Galatasaray", "en-US"));
        Assert.Equal("https://www.transfermarkt.com.tr/schnellsuche/ergebnis/schnellsuche?query=Leif%20Davis",
            TransfermarktLinks.SearchUrl("Leif Davis", null));
    }

    [Fact]
    public void Parse_ReadsBothKeys_FiltersPlayers_AndSkipsDuplicatesAndBlanks()
    {
        const string csv = "﻿reep_id,type,name,key_api_football,key_transfermarkt\n"
                           + "r1,player,\"Icardi, Mauro\",1100,68863\n"
                           + "r2,coach,Okan Buruk,9999,50100\n"          // Teknik direktör: oyuncu içe aktarmasına girmez
                           + "r3,player,No Tm,1200,\n"                   // Transfermarkt numarası yok
                           + "r4,player,Duplicate,1100,1\n"              // Aynı API numarası: ilki kalır
                           + "r5,player,\"Quote \"\"Q\"\" Name\",1300,555\r\n";

        var links = TransfermarktImportJob.Parse(new StringReader(csv), TransfermarktLinkKinds.Player, Now);

        Assert.Equal(2, links.Count);
        Assert.Equal((1100, 68863, "Icardi, Mauro"), (links[0].ApiFootballId, links[0].TransfermarktId, links[0].Name));
        Assert.Equal(("Quote \"Q\" Name", 555), (links[1].Name, links[1].TransfermarktId));
        Assert.All(links, l => Assert.Equal((TransfermarktLinkKinds.Player, Now), (l.Kind, l.ImportedAt)));
    }

    [Fact]
    public void Parse_Teams_HasNoTypeColumn_AndMissingColumnsYieldNothing()
    {
        var teams = TransfermarktImportJob.Parse(new StringReader("reep_id,name,key_transfermarkt,key_api_football\nt1,Galatasaray,141,645"),
            TransfermarktLinkKinds.Team, Now);
        var broken = TransfermarktImportJob.Parse(new StringReader("version https://git-lfs.github.com/spec/v1\noid sha256:abc"),
            TransfermarktLinkKinds.Team, Now);

        Assert.Equal((645, 141), (Assert.Single(teams).ApiFootballId, teams[0].TransfermarktId));
        Assert.Equal("galatasaray", teams[0].NameKey);
        Assert.Empty(broken);
    }

    // reep'te ad İngilizce ("FC Bayern Munich"); kicker / worldfootball / Capology / Club Elo kimlikleri ek ad anahtarı olur.
    [Fact]
    public void Parse_AddsAliasKeysFromSlugColumns()
    {
        const string csv = "name,key_transfermarkt,key_kicker,key_worldfootball,key_capology,key_clubelo,key_api_football\n" +
                           "FC Bayern Munich,27,fc-bayern-muenchen,bayern-muenchen,bayern-munich,Bayern,157\n" +
                           "Konyaspor,2293,,,,,\n";

        var teams = TransfermarktImportJob.Parse(new StringReader(csv), TransfermarktLinkKinds.Team, Now);

        // "fc-bayern-muenchen" ile "bayern-muenchen" aynı anahtar ("bayern muenchen"); "bayern-munich" adla aynı: tek kez.
        Assert.Equal(new[] { (157, 27, "bayern munich"), (0, 27, "bayern muenchen"), (0, 27, "bayern"), (0, 2293, "konyaspor") },
            teams.Select(t => (t.ApiFootballId, t.TransfermarktId, t.NameKey)));
        Assert.All(teams.Take(3), t => Assert.Equal("FC Bayern Munich", t.Name));
    }

    [Theory]
    [InlineData("Bayern München", new[] { "bayern munchen", "bayern muenchen" })]
    [InlineData("Borussia Mönchengladbach", new[] { "borussia monchengladbach", "borussia moenchengladbach" })]
    [InlineData("Galatasaray", new[] { "galatasaray" })]
    public void NameKeys_AddsGermanSpelling_WhenDifferent(string name, string[] expected) =>
        Assert.Equal(expected, TransfermarktLinks.NameKeys(name));

    // Kulüpte API-Football numarası boş olsa da satır alınır (adla bulunmak için); oyuncuda alınmaz.
    [Fact]
    public void Parse_KeepsTeamsWithoutApiId_ButNotPlayers()
    {
        const string csv = "name,type,key_api_football,key_transfermarkt\nIpswich Town,player,,677\nKonyaspor,player,,2293\n";

        var teams = TransfermarktImportJob.Parse(new StringReader(csv.Replace(",player,", ",,")), TransfermarktLinkKinds.Team, Now);
        var players = TransfermarktImportJob.Parse(new StringReader(csv), TransfermarktLinkKinds.Player, Now);

        Assert.Equal(new[] { (0, 677, "ipswich town"), (0, 2293, "konyaspor") },
            teams.Select(t => (t.ApiFootballId, t.TransfermarktId, t.NameKey)));
        Assert.Empty(players);
    }

    [Theory]
    [InlineData("Beşiktaş JK", "besiktas")]
    [InlineData("1. FC Köln", "koln")]
    [InlineData("Paris Saint-Germain", "paris saint germain")]
    [InlineData("FC Barcelona", "barcelona")]
    public void NameKey_DropsAccentsAndClubAffixes(string name, string expected) =>
        Assert.Equal(expected, TransfermarktLinks.NameKey(name));

    [Theory]
    [InlineData("Coventry", 990)]     // Ön ek: Coventry City (kadın takımı ve daha yeni kulüpler elenir/sonra gelir)
    [InlineData("Ipswich", 677)]
    [InlineData("Konyaspor", 2293)]   // Tam eşleşme, U19 takımına bakılmaz
    [InlineData("Inter", 46)]         // Birden fazla "Inter ...": numarası en küçük olan
    [InlineData("Xy", null)]          // Çok kısa
    [InlineData("Unknown FC", null)]
    public void PickTeam_PrefersExact_ThenPrefix_SkipsNonFirstTeams_LowestId(string apiName, int? expected)
    {
        var candidates = new[]
        {
            ("Coventry City", 990), ("Coventry City Women", 40), ("Coventry United", 61000),
            ("Ipswich Town", 677), ("Ipswich Town U21", 30),
            ("Konyaspor", 2293), ("Konyaspor U19", 15), ("Konyaspor Kadın", 10),
            ("Inter Milan", 46), ("Inter Turku", 3400), ("Inter Miami CF", 69261)
        }.Select(c => (TransfermarktLinks.NameKey(c.Item1), c.Item2));

        Assert.Equal(expected, TransfermarktLinks.PickTeam(candidates, TransfermarktLinks.NameKey(apiName)));
    }

    // Uç anonim çalışır (yeni sekmede token yok): eşleşme varsa profile, yoksa aramaya 302.
    [Fact]
    public async Task Redirect_GoesToProfile_WhenMapped_ElseToSearch()
    {
        var testFactory = factory.WithTestJwt();
        using (var scope = testFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.TransfermarktLinks.Add(new TransfermarktLink { Kind = TransfermarktLinkKinds.Team, ApiFootballId = 987645, TransfermarktId = 141, Name = "Galatasaray", ImportedAt = Now });
            await db.SaveChangesAsync();
        }
        var client = testFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var mapped = await client.GetAsync("/api/links/transfermarkt/team/987645?lang=tr");
        var unmapped = await client.GetAsync("/api/links/transfermarkt/player/987001?name=Leif%20Davis&lang=en");
        // "coach" artık geçerli (hoca adı => profil / arama, ManualNamesTests); bilinmeyen tür 404.
        var badKind = await client.GetAsync("/api/links/transfermarkt/referee/1");

        Assert.Equal(HttpStatusCode.Redirect, mapped.StatusCode);
        Assert.Equal("https://www.transfermarkt.com.tr/galatasaray/startseite/verein/141", mapped.Headers.Location!.AbsoluteUri);
        Assert.Equal("https://www.transfermarkt.com/schnellsuche/ergebnis/schnellsuche?query=Leif%20Davis", unmapped.Headers.Location!.AbsoluteUri);
        Assert.Equal(HttpStatusCode.NotFound, badKind.StatusCode);
    }

    // API-Football numarası eşleşmeyen kulüp adından bulunur (ör. API "Ipswich" => reep "Ipswich Town").
    [Fact]
    public async Task Redirect_FindsTeamByName_WhenIdNotMapped()
    {
        var testFactory = factory.WithTestJwt();
        using (var scope = testFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.TransfermarktLinks.Add(new TransfermarktLink { Kind = TransfermarktLinkKinds.Team, ApiFootballId = 0, TransfermarktId = 677, Name = "Ipswich Town", NameKey = "ipswich town", ImportedAt = Now });
            await db.SaveChangesAsync();
        }
        var client = testFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/api/links/transfermarkt/team/987057?name=Ipswich&lang=tr");

        Assert.Equal("https://www.transfermarkt.com.tr/ipswich-town/startseite/verein/677", response.Headers.Location!.AbsoluteUri);
    }

    // API "Bayern München" => düz anahtarla ("bayern munchen") yok, Almanca yazımla ek ad satırı ("bayern muenchen") bulunur.
    [Fact]
    public async Task Redirect_FindsTeamByGermanSpellingAlias()
    {
        var testFactory = factory.WithTestJwt();
        using (var scope = testFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.TransfermarktLinks.AddRange(
                new TransfermarktLink { Kind = TransfermarktLinkKinds.Team, ApiFootballId = 0, TransfermarktId = 27, Name = "FC Bayern Munich", NameKey = "bayern munich", ImportedAt = Now },
                new TransfermarktLink { Kind = TransfermarktLinkKinds.Team, ApiFootballId = 0, TransfermarktId = 27, Name = "FC Bayern Munich", NameKey = "bayern muenchen", ImportedAt = Now });
            await db.SaveChangesAsync();
        }
        var client = testFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/api/links/transfermarkt/team/987157?name=" + Uri.EscapeDataString("Bayern München") + "&lang=tr");

        Assert.Equal("https://www.transfermarkt.com.tr/fc-bayern-munich/startseite/verein/27", response.Headers.Location!.AbsoluteUri);
    }
}
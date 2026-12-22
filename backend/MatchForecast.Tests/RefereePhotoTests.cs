using System.Text.Json;
using MatchForecast.Infrastructure.Referees;
using Xunit;

namespace MatchForecast.Tests;

// Hakem fotoğrafı: Wikidata arama sonucunun hakem olup olmadığı ve P18 (görsel) => Commons adresleri.
public class RefereePhotoTests
{
    [Theory]
    [InlineData("Turkish football referee", true)]
    [InlineData("association football referee", true)]
    [InlineData("Türk futbol hakemi", true)]
    [InlineData("Turkish footballer", false)]
    [InlineData("", false)]
    public void IsRefereeDescription_AcceptsOnlyReferees(string description, bool expected) =>
        Assert.Equal(expected, WikidataRefereePhotoProvider.IsRefereeDescription(description));

    [Fact]
    public void ParseImage_BuildsCommonsUrls_FromFirstP18()
    {
        using var doc = JsonDocument.Parse("""
            { "entities": { "Q1": { "claims": { "P18": [
                { "mainsnak": { "datavalue": { "value": "Cüneyt Çakır 2018.jpg", "type": "string" } } }
            ] } } } }
            """);

        var photo = WikidataRefereePhotoProvider.ParseImage(doc.RootElement, "Q1");

        Assert.Equal("https://commons.wikimedia.org/wiki/Special:FilePath/C%C3%BCneyt_%C3%87ak%C4%B1r_2018.jpg?width=160", photo!.Url);
        Assert.Equal("https://commons.wikimedia.org/wiki/File:C%C3%BCneyt_%C3%87ak%C4%B1r_2018.jpg", photo.SourcePage);
    }

    [Fact]
    public void ParseImage_ReturnsNull_WhenNoImage()
    {
        using var doc = JsonDocument.Parse("""{ "entities": { "Q1": { "claims": { "P27": [] } } } }""");
        Assert.Null(WikidataRefereePhotoProvider.ParseImage(doc.RootElement, "Q1"));
    }
}
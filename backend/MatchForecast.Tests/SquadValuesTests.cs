using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Kadro değerleri statik dosyadan (Data/squad-values.json); yalnızca UEFA maçlarında, ad eşleştirmesiyle.
public class SquadValuesTests
{
    private static MatchSummary Uefa(string home, string away) =>
        new(1, DateTimeOffset.Now, "UEFA Champions League", "World", home, away, "NS");

    [Theory]
    [InlineData("Fenerbahçe", "fenerbahce")]
    [InlineData("İstanbul Başakşehir FK", "istanbul basaksehir")]
    [InlineData("1. FC Köln", "koln")]
    [InlineData("FC Schalke 04", "schalke")]
    [InlineData("Brighton & Hove Albion", "brighton hove albion")]
    [InlineData("Paris Saint-Germain", "paris saint germain")]
    [InlineData("AC Milan", "milan")]
    public void Normalize_IgnoresCaseAccentsAffixesAndYears(string name, string expected) =>
        Assert.Equal(expected, SquadValues.Normalize(name));

    [Theory]
    [InlineData("Fenerbahçe", 261_000_000L)]
    [InlineData("Fenerbahce", 261_000_000L)]
    [InlineData("Bayern München", 1_040_000_000L)]
    [InlineData("Bayern Munich", 1_040_000_000L)]
    [InlineData("FC Koln", 154_100_000L)]
    [InlineData("Paris Saint Germain", 1_360_000_000L)]
    [InlineData("Inter", 730_300_000L)]
    [InlineData("LASK Linz", null)] // dosyada yok: değer gösterilmez
    public void Find_MatchesApiFootballNames(string team, long? expected) =>
        Assert.Equal(expected, SquadValues.Find(team));

    // Dosya bozulmasın: yüklenir, makul sayıda takım içerir.
    [Fact]
    public void File_Loads()
    {
        Assert.True(SquadValues.Count > 130);
    }

    [Fact]
    public void Apply_AddsValues_OnlyForUefa_KeepingExistingForm()
    {
        var report = new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, null,
            [new TeamForm("LASK Linz", "WWDLW", 3, null, null, null)]);

        var uefa = SquadValues.Apply(Uefa("LASK Linz", "Fenerbahçe"), report)!;

        Assert.Equal(new[] { "LASK Linz", "Fenerbahçe" }, uefa.Form!.Select(f => f.Team));
        Assert.Equal(("WWDLW", (long?)null), (uefa.Form[0].Last5, uefa.Form[0].SquadValueEur)); // LASK dosyada yok
        Assert.Equal(261_000_000L, uefa.Form[1].SquadValueEur);

        var league = Uefa("Galatasaray", "Fenerbahçe") with { League = "Süper Lig", Country = "Turkey" };
        Assert.Same(report, SquadValues.Apply(league, report));
        Assert.Null(SquadValues.Apply(Uefa("LASK Linz", "Sturm Graz"), null)); // iki takım da yok: değişmez
    }
}
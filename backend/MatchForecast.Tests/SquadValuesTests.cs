using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Kadro değerleri statik dosyadan (Data/squad-values.json), ad eşleştirmesiyle; ekranda her ligde, prompt'ta yalnızca UEFA'da.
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
    [InlineData("Amed", 31_800_000L)] // API-Football adı; dosyada Amedspor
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
    public void Apply_AddsValues_InAnyCompetition_KeepingExistingForm()
    {
        var report = new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, null,
            [new TeamForm("LASK Linz", "WWDLW", 3, null, null, null)]);

        var form = SquadValues.Apply(Uefa("LASK Linz", "Fenerbahçe"), report)!.Form!;

        Assert.Equal(new[] { "LASK Linz", "Fenerbahçe" }, form.Select(f => f.Team));
        Assert.Equal(("WWDLW", (long?)null), (form[0].Last5, form[0].SquadValueEur)); // LASK dosyada yok
        Assert.Equal(261_000_000L, form[1].SquadValueEur);

        var league = Uefa("Çorum FK", "Amed") with { League = "Süper Lig", Country = "Turkey" };
        var leagueForm = SquadValues.Apply(league, null)!.Form!;
        Assert.Equal(new long?[] { 61_700_000L, 31_800_000L }, leagueForm.Select(f => f.SquadValueEur));
        Assert.Null(SquadValues.Apply(Uefa("LASK Linz", "Sturm Graz"), null)); // iki takım da yok: değişmez
    }
}
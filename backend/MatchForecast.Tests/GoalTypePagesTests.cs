using MatchForecast.Api.Services.Referees;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Lig gollerinin türü TFF'nin sayfalarından okunur (GoalTypePages).
public class GoalTypePagesTests
{
    private const string Season = """
        <td class="x"><a href="/Default.aspx?pageID=28&kulupId=3590">BEŞİKTAŞ A.Ş.</a></td>
        <td nowrap="nowrap"><a href="/Default.aspx?pageID=29&macId=1">3 - 0</a></td>
        <td align="Right"><a href="/Default.aspx?pageID=28&kulupId=4123">ERZURUMSPOR FK</a></td>
        <td class="x"><a href="/Default.aspx?pageID=28&kulupId=4123">ERZURUMSPOR FK</a></td>
        <td nowrap="nowrap"><a href="/Default.aspx?pageID=29&macId=2">-</a></td>
        <td align="Right"><a href="/Default.aspx?pageID=28&kulupId=3590">BEŞİKTAŞ A.Ş.</a></td>
        """;

    private const string MatchPage = """
        <span id="c_grdTakim1_rptGoller_ctl00_Label3">Goller</span><a id="c_grdTakim1_rptGoller_ctl01_lblGol" href="#">EMİRHAN TOPÇU,21.dk (H)</a>
        <a id="c_grdTakim1_rptGoller_ctl02_lblGol" href="#">LEANDRO TROSSARD,27.dk (F)</a><a id="c_grdTakim2_rptGoller_ctl01_lblGol" href="#">A,90+3.dk (K)</a>
        <span id="c_tGolTipleri_ctl01_lblGolTipi">H:H - Kafa</span>
        """;

    [Fact]
    public void ParseMatches_ReadsPlayedMatchesOnly()
    {
        Assert.Equal([new GoalTypePages.Played(1, "BEŞİKTAŞ A.Ş.", "ERZURUMSPOR FK", 3, 0)], GoalTypePages.ParseMatches(Season));
        Assert.Empty(GoalTypePages.ParseMatches("<html>bakım</html>"));
    }

    [Fact]
    public void ParseCodes_ReadsBothTeams() => Assert.Equal(new GoalTypePages.Codes("HF", "K"), GoalTypePages.ParseCodes(MatchPage));

    // Sayfadaki K, golü yiyen takımın altındadır: 3-0'ın bir golü rakipten.
    [Fact]
    public void FitsScore_CountsOwnGoalsForTheOpponent()
    {
        Assert.True(GoalTypePages.FitsScore(new("HF", "K"), new(1, "A", "B", 3, 0)));
        Assert.False(GoalTypePages.FitsScore(new("HF", "K"), new(1, "A", "B", 2, 1)));
    }

    [Fact]
    public void ClubName_AndCount()
    {
        var matches = GoalTypePages.ParseMatches(Season);

        Assert.Equal("BEŞİKTAŞ A.Ş.", GoalTypePages.ClubName(matches, "Beşiktaş"));
        Assert.Null(GoalTypePages.ClubName(matches, "Eskişehirspor"));
        Assert.Equal(new GoalTypes(3, 2, 1, 1), GoalTypePages.Count(["HF", "", "PFK"]));
        Assert.Null(GoalTypePages.Count(["HF", "F"]));
    }
}

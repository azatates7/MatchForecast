using MatchForecast.Api.Services.Absences;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Eksik listesi, açıklanan resmi maç kadrosuyla çelişmemeli (aynı oyuncu hem sakat hem ilk 11'de).
public class OfficialSquadTests
{
    private const string Team = "Trabzonspor";

    private static TeamAbsence Absence(string player, string status, int? id = null) =>
        new(Team, player, status, new LocalizedText("Kas sakatlığı", "Muscle injury"), PlayerId: id);

    private static TeamLineup Lineup(string kind = TeamLineup.Official, params LineupPlayer[] bench) =>
        new(Team, "4-2-3-1", [new LineupPlayer("Mohamed Salah", PlayerId: 306), new LineupPlayer("B. Yılmaz", PlayerId: 7)], kind,
            Substitutes: bench.Length > 0 ? bench : null);

    private static IReadOnlyList<TeamAbsence> Reconcile(TeamLineup lineup, params TeamAbsence[] players) =>
        OfficialSquad.Reconcile(AbsenceReport.UnavailableReport() with { Players = players }, [lineup])!.Players;

    [Fact]
    public void Reconcile_RemovesPlayer_WhoIsInTheOfficialSquad()
    {
        var bench = new LineupPlayer("A. Batagov", PlayerId: 50);

        Assert.Empty(Reconcile(Lineup(bench: bench),
            Absence("M. Salah", TeamAbsence.Injured, 306), Absence("Mohamed Salah", TeamAbsence.Injured), Absence("Arsenii Batagov", TeamAbsence.Injured)));
    }

    [Fact]
    public void Reconcile_KeepsOtherPlayers_WithTheSameSurname()
    {
        var kept = Reconcile(Lineup(), Absence("A. Yılmaz", TeamAbsence.Injured), Absence("Burak Yılmaz", TeamAbsence.Injured, 99));

        Assert.Equal(2, kept.Count);
    }

    [Fact]
    public void Reconcile_MarksDoubtfulPlayer_NotInSquad_OnlyWhenBenchIsKnown()
    {
        var doubtful = Absence("P. Onuachu", TeamAbsence.Doubtful, 12);

        Assert.Equal(TeamAbsence.NotInSquad, Assert.Single(Reconcile(Lineup(bench: new LineupPlayer("X. Y", PlayerId: 60)), doubtful)).Status);
        Assert.Equal(TeamAbsence.Doubtful, Assert.Single(Reconcile(Lineup(), doubtful)).Status);
    }

    [Fact]
    public void Reconcile_IgnoresProbableLineups()
    {
        Assert.Single(Reconcile(Lineup(TeamLineup.Probable), Absence("M. Salah", TeamAbsence.Injured, 306)));
    }
}

using System.Text.Json;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Form satırının sırası ve iç saha / deplasman ortalamaları API-Football puan durumundan.
public class StandingsFormTests
{
    private static StandingRow Row(int rank, int? id, string team, VenueRecord? home, VenueRecord? away) =>
        new(rank, id, team, null, 14, 0, 0, 0, 0, 0, 0, 0, null, null, Home: home, Away: away);

    private static readonly LeagueStandings Table = new("Süper Lig", null,
    [
        Row(5, 1004, "Kasımpaşa", new VenueRecord(7, 14, 6), new VenueRecord(7, 8, 9)),
        Row(10, 994, "Göztepe", new VenueRecord(7, 12, 7), new VenueRecord(6, 11, 14)),
        Row(18, 3603, "Eyüpspor", new VenueRecord(0, 0, 0), null),
    ]);

    [Fact]
    public void Apply_UsesHomeSplitForHome_AwaySplitForAway()
    {
        var home = StandingsForm.Apply(null, "Kasımpaşa", 1004, Table, home: true)!;
        var away = StandingsForm.Apply(new TeamForm("Göztepe", "WLWLW", 3, null, null, null), "Göztepe", 994, Table, home: false)!;

        Assert.Equal((5, 7, 2.0, 0.86), (home.LeaguePosition!.Value, home.VenueMatches!.Value, home.VenueGoalsFor!.Value, home.VenueGoalsAgainst!.Value));
        Assert.Equal(("WLWLW", 10, 6, 1.83, 2.33), (away.Last5, away.LeaguePosition!.Value, away.VenueMatches!.Value, away.VenueGoalsFor!.Value, away.VenueGoalsAgainst!.Value));
    }

    [Fact]
    public void Apply_ByName_NoVenueGames_AndMissingTable()
    {
        var byName = StandingsForm.Apply(null, "Eyüpspor", null, Table, home: true)!;
        Assert.Equal((18, 0), (byName.LeaguePosition!.Value, byName.VenueMatches!.Value));
        Assert.Null(byName.VenueGoalsFor); // o sahada henüz maç yok: ortalama yok

        var current = new TeamForm("Galatasaray", "WWWWW", null, null, null, null);
        Assert.Same(current, StandingsForm.Apply(current, "Galatasaray", 645, Table, home: true)); // tabloda yok
        Assert.Same(current, StandingsForm.Apply(current, "Galatasaray", 645, null, home: true));  // kupa: tablo yok
    }

    // Motivasyon: puan, lidere fark ve küme düşme bölgesine göre fark (bölge "Relegation" açıklamasıyla başlar).
    [Fact]
    public void Apply_AddsPoints_LeaderGap_AndRelegationMargin()
    {
        StandingRow P(int rank, int id, int points, string? description) =>
            new(rank, id, $"T{rank}", null, 15, 0, 0, 0, 0, 0, 0, points, null, description);
        var table = new LeagueStandings("Süper Lig", null,
            [P(1, 1, 38, "Promotion - Champions League"), P(2, 2, 30, null), P(3, 3, 14, null), P(4, 4, 12, "Relegation - 1. Lig"), P(5, 5, 9, "Relegation - 1. Lig")]);

        var leader = StandingsForm.Apply(null, "T1", 1, table, home: true)!;
        var inZone = StandingsForm.Apply(null, "T5", 5, table, home: false)!;

        Assert.Equal((38, 15, 0, 26, "Promotion - Champions League"), (leader.Points!.Value, leader.Played!.Value, leader.PointsToLeader!.Value, leader.RelegationMargin!.Value, leader.Zone));
        Assert.Equal((29, -5), (inZone.PointsToLeader!.Value, inZone.RelegationMargin!.Value)); // güvenli son sıra (14 puan) ile fark
        Assert.Null(StandingsForm.RelegationMargin(Table.Rows, Table.Rows[0])); // tabloda bölge açıklaması yok
    }

    [Fact]
    public void ParseStandingGroups_ReadsHomeAndAwaySplits()
    {
        using var doc = JsonDocument.Parse("""
            { "response": [ { "league": { "name": "Süper Lig", "standings": [ [
              { "rank": 5, "team": { "id": 1004, "name": "Kasımpaşa" }, "points": 26, "goalsDiff": 7,
                "all": { "played": 14, "win": 7, "draw": 5, "lose": 2, "goals": { "for": 22, "against": 15 } },
                "home": { "played": 7, "win": 4, "draw": 3, "lose": 0, "goals": { "for": 14, "against": 6 } },
                "away": { "played": 7, "win": 3, "draw": 2, "lose": 2, "goals": { "for": 8, "against": 9 } } } ] ] } } ] }
            """);

        var row = ApiFootballOddsProvider.ParseStandingGroups(doc.RootElement).Groups.Single().Rows.Single();

        Assert.Equal(new VenueRecord(7, 14, 6), row.Home);
        Assert.Equal(new VenueRecord(7, 8, 9), row.Away);
    }
}
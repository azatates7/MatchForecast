using System.Text.Json;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// API-Football'un maça özel eksik listesi (sarı kart cezası vb.) ve basında muhtemel 11 yoksa son maçların 11'lerinden yedek 11.
public class InjuriesAndRecentLineupsTests
{
    private static readonly MatchSummary Match =
        new(1, new DateTimeOffset(2026, 12, 11, 20, 0, 0, TimeSpan.FromHours(3)), "Süper Lig", "Turkey", "Çorum FK", "Amed SK", "NS", HomeTeamId: 100, AwayTeamId: 200);

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> Squads = new Dictionary<string, IReadOnlyList<SquadPlayer>>
    {
        ["Amed SK"] = [new SquadPlayer(10, "Dia Saba", SquadPlayer.Attacker, 14, "saba.png"), new SquadPlayer(11, "Furkan Soyalp", SquadPlayer.Midfielder, 13, null)]
    };

    [Fact]
    public void ParseInjuries_ReadsPlayerTeamTypeAndReason_AndSkipsDuplicates()
    {
        var root = JsonDocument.Parse("""
            { "response": [
              { "player": { "id": 10, "name": "D. Saba", "type": "Missing Fixture", "reason": "Yellow Cards" }, "team": { "id": 200 } },
              { "player": { "id": 10, "name": "D. Saba", "type": "Missing Fixture", "reason": "Yellow Cards" }, "team": { "id": 200 } },
              { "player": { "id": 12, "name": "E. Krasniqi", "type": "Questionable", "reason": "Knock" }, "team": { "id": 200 } },
              { "player": { "name": "" }, "team": { "id": 200 } }
            ] }
            """).RootElement;

        var injuries = ApiFootballOddsProvider.ParseInjuries(root);

        Assert.Equal(2, injuries.Count);
        Assert.Equal(new FixtureInjury(200, 10, "D. Saba", FixtureInjury.Missing, "Yellow Cards"), injuries[0]);
        Assert.Equal(FixtureInjury.Questionable, injuries[1].Type);
    }

    [Fact]
    public void ToAbsences_MapsCardsToSuspended_AndEnrichesFromSquad()
    {
        FixtureInjury[] injuries =
        [
            new(200, 10, "D. Saba", FixtureInjury.Missing, "Yellow Cards"),
            new(200, 12, "E. Krasniqi", FixtureInjury.Missing, "Knee Injury"),
            new(100, 30, "Umut", FixtureInjury.Questionable, "Knock"),
            new(999, 40, "Other", FixtureInjury.Missing, "Red Card"),
        ];

        var absences = ApiFootballInjuries.ToAbsences(injuries, Match, Squads);

        Assert.Equal(3, absences.Count);
        Assert.Equal(("Amed SK", TeamAbsence.Suspended, "Sarı kart cezası", (int?)14), (absences[0].Team, absences[0].Status, absences[0].Reason.Tr, absences[0].Number));
        Assert.Equal((TeamAbsence.Injured, "Diz sakatlığı", "Knee Injury"), (absences[1].Status, absences[1].Reason.Tr, absences[1].Reason.En));
        Assert.Equal(("Çorum FK", TeamAbsence.Doubtful), (absences[2].Team, absences[2].Status));
    }

    [Fact]
    public void Merge_AddsMissingPlayers_AndUpgradesToSuspended_KeepingGeminiEntries()
    {
        TeamAbsence[] gemini =
        [
            new("Amed SK", "Dia Saba", TeamAbsence.Doubtful, LocalizedText.Of("Belirsiz", "Unclear"), PlayerId: 10),
            new("Amed SK", "Ali Turap Bülbül", TeamAbsence.Injured, LocalizedText.Of("Darbe", "Knock")),
        ];
        TeamAbsence[] api =
        [
            new("Amed SK", "D. Saba", TeamAbsence.Suspended, LocalizedText.Of("Sarı kart cezası", "Yellow card suspension"), PlayerId: 10),
            new("Amed SK", "Furkan Soyalp", TeamAbsence.Suspended, LocalizedText.Of("Sarı kart cezası", "Yellow card suspension"), PlayerId: 11),
            new("Amed SK", "A. Bülbül", TeamAbsence.Injured, LocalizedText.Of("Sakatlık", "Injury")),
        ];

        var merged = ApiFootballInjuries.Merge(gemini, api);

        Assert.Equal(["Dia Saba", "Ali Turap Bülbül", "Furkan Soyalp"], merged.Select(a => a.Player));
        Assert.Equal((TeamAbsence.Suspended, "Sarı kart cezası"), (merged[0].Status, merged[0].Reason.Tr));
        Assert.Equal("Darbe", merged[1].Reason.Tr);
        Assert.Contains("Amed SK – D. Saba: Suspended (Sarı kart cezası)", ApiFootballInjuries.Prompt(api));
        Assert.Equal("", ApiFootballInjuries.Prompt([]));
    }

    private static LineupPlayer P(int id, string position) => new($"P{id}", PlayerId: id, Position: position);

    private static TeamLineup Xi(params int[] ids) => new("Amed SK", "4-4-2",
        ids.Select((id, i) => P(id, i == 0 ? SquadPlayer.Goalkeeper : i <= 4 ? SquadPlayer.Defender : i <= 8 ? SquadPlayer.Midfielder : SquadPlayer.Attacker)).ToList(),
        TeamLineup.Official);

    [Fact]
    public void RecentLineups_UsesLatestXi_AndReplacesRuledOutPlayerWithMostFrequentSamePositionStarter()
    {
        TeamLineup[] recent =
        [
            Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11),
            Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 11),
            Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 13),
        ];
        TeamAbsence[] ruledOut = [new("Amed SK", "P10", TeamAbsence.Suspended, LocalizedText.Of("Ceza", "Ban"), PlayerId: 10)];

        var xi = RecentLineups.Build("Amed SK", recent, ruledOut);

        Assert.NotNull(xi);
        Assert.Equal(TeamLineup.Probable, xi.Kind);
        Assert.Equal("4-4-2", xi.Formation);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 11], xi.Players.Select(p => p.PlayerId!.Value));
    }

    [Fact]
    public void RecentLineups_ReturnsNull_WhenNoSamePositionReplacementOrNoMatches()
    {
        TeamLineup[] recent = [Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11)];
        TeamAbsence[] ruledOut = [new("Amed SK", "P1", TeamAbsence.Injured, LocalizedText.Of("Sakat", "Injured"), PlayerId: 1)];

        Assert.Null(RecentLineups.Build("Amed SK", recent, ruledOut));
        Assert.Null(RecentLineups.Build("Amed SK", [], []));
        Assert.Equal(11, RecentLineups.Build("Amed SK", recent, [])!.Players.Count);
    }

    [Fact]
    public void Bench_TakesMostFrequentMatchdaySquadPlayers_NotInXiAndNotRuledOut()
    {
        // Son 3 maçın kadroları (11 + yedek): 11'de olmayan, kesin eksik olmayan, en sık kadroda olan oyuncular; sayı en büyük yedek sayısı (3).
        TeamLineup[] recent =
        [
            Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11) with { Substitutes = [P(20, SquadPlayer.Attacker), P(21, SquadPlayer.Defender), P(22, SquadPlayer.Goalkeeper)] },
            Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 11) with { Substitutes = [P(20, SquadPlayer.Attacker), P(23, SquadPlayer.Midfielder)] },
            Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 13) with { Substitutes = [P(21, SquadPlayer.Defender), P(24, SquadPlayer.Midfielder)] },
        ];
        var xi = Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 11) with { Kind = TeamLineup.Probable };
        TeamAbsence[] ruledOut = [new("Amed SK", "P21", TeamAbsence.Injured, LocalizedText.Of("Sakat", "Injured"), PlayerId: 21)];

        var bench = RecentLineups.Bench(xi, recent, ruledOut);

        // 20 iki kez kadroda; 21 sakat; birer kez kadroda olanlardan en yeni maçtakiler (10 ilk 11, 22 yedek) seçilir.
        Assert.Equal([20, 10, 22], bench.Select(p => p.PlayerId!.Value));
        Assert.Empty(RecentLineups.Bench(xi, [Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11)], []));
    }

    [Fact]
    public void Bench_PrefersLatestMatchSquad_OverOlderFrequentPlayers()
    {
        // 20 ve 21 eski iki maçta yedekte; 22 yalnızca en son maçta kadroda (örn. geçen maç sonradan oyuna giren). Yedek sayısı 2: 22 dışarıda kalmamalı.
        TeamLineup[] recent =
        [
            Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11) with { Substitutes = [P(22, SquadPlayer.Attacker), P(20, SquadPlayer.Defender)] },
            Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11) with { Substitutes = [P(20, SquadPlayer.Defender), P(21, SquadPlayer.Midfielder)] },
            Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11) with { Substitutes = [P(20, SquadPlayer.Defender), P(21, SquadPlayer.Midfielder)] },
        ];
        var xi = Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11) with { Kind = TeamLineup.Probable };

        Assert.Equal([20, 22], RecentLineups.Bench(xi, recent, []).Select(p => p.PlayerId!.Value));
    }

    [Fact]
    public void IncludesRuledOut_IsTrueOnlyForProbableXiWithACertainAbsentee()
    {
        var probable = Xi(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11) with { Kind = TeamLineup.Probable };
        TeamAbsence[] suspended = [new("Amed SK", "P10", TeamAbsence.Suspended, LocalizedText.Of("Ceza", "Ban"), PlayerId: 10)];
        TeamAbsence[] doubtful = [new("Amed SK", "P10", TeamAbsence.Doubtful, LocalizedText.Of("Şüpheli", "Doubtful"), PlayerId: 10)];

        Assert.True(RecentLineups.IncludesRuledOut(probable, suspended));
        Assert.False(RecentLineups.IncludesRuledOut(probable, doubtful));
        Assert.False(RecentLineups.IncludesRuledOut(probable with { Kind = TeamLineup.Official }, suspended));
    }
}
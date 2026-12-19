using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Tests;

// Muhtemel skor, teknik direktör, resmi/muhtemel 11, PPDA, maç öncesi yenileme zamanı ve iş geçmişi (job_runs).
public class MatchDetailsTests
{
    private static readonly MatchSummary Match = new(1, DateTimeOffset.Now.AddHours(3), "Süper Lig", "Turkey", "Galatasaray", "Fenerbahce", "NS",
        HomeTeamId: 645, AwayTeamId: 611);

    // ---- Muhtemel skor (Dixon-Coles tablosu; beklenen değerler Python ile hesaplandı) ----

    [Fact]
    public void Projection_ListsMostLikelyScores()
    {
        var ai = new AiStatsResponse("x", "x", new AiMetric(1.6, "a"), new AiMetric(1.0, "b"), new AiMetric(1.1, "c"),
            new AiMetric(10.2, "d"), new AiMetric(4.6, "e"), new AiMetric(0.2, "f"));

        var outcomes = ProjectionBuilder.Build(ai, new ForecastOptions(), NullLogger.Instance).Outcomes;

        Assert.Equal(3, outcomes.LikelyScores!.Count);
        Assert.Equal(new ScoreChance(1, 1, 13), outcomes.LikelyScores[0]);
        Assert.Equal(new ScoreChance(1, 0, 11), outcomes.LikelyScores[1]);
        Assert.Equal(new[] { new ScoreChance(0, 0, 34), new ScoreChance(1, 0, 22), new ScoreChance(0, 1, 13) }, outcomes.LikelyFirstHalfScores);
    }

    [Fact]
    public void Projection_WithoutFirstHalf_HasNoFirstHalfScores()
    {
        var ai = new AiStatsResponse("x", "x", new AiMetric(1.6, "a"), new AiMetric(1.0, "b"), null, null, null, null);

        var outcomes = ProjectionBuilder.Build(ai, new ForecastOptions(), NullLogger.Instance).Outcomes;

        Assert.NotNull(outcomes.LikelyScores);
        Assert.Null(outcomes.LikelyFirstHalfScores);
    }

    // ---- Teknik direktör (/coachs) ----

    [Fact]
    public void ParseCoach_PicksCurrentCoachOfTheTeam()
    {
        using var doc = JsonDocument.Parse("""
            { "response": [
              { "name": "Eski Hoca", "career": [ { "team": { "id": 645 }, "start": "2020-07-01", "end": "2022-06-30" } ] },
              { "name": "O. Buruk", "firstname": "Okan", "lastname": "Buruk", "career": [ { "team": { "id": 645 }, "start": "2022-06-10", "end": null },
                                                 { "team": { "id": 1 }, "start": "2018-01-01", "end": "2022-06-01" } ] },
              { "name": "Başka Takımda", "career": [ { "team": { "id": 7 }, "start": "2024-01-01", "end": null } ] } ] }
            """);

        Assert.Equal("Okan Buruk", ApiFootballOddsProvider.ParseCoach(doc.RootElement, 645));
        Assert.Null(ApiFootballOddsProvider.ParseCoach(doc.RootElement, 999));
    }

    // Hoca son maçından sonra ayrıldı (bitiş tarihi düştü), yeni hoca atandı: ayrılan Former'da, yeni hoca başlangıç tarihiyle Current.
    [Fact]
    public void ParseCoachRecord_ListsDepartedCoaches_AndStartOfCurrent()
    {
        using var doc = JsonDocument.Parse("""
            { "response": [
              { "name": "G. van Bronckhorst", "firstname": "Giovanni", "career": [ { "team": { "id": 209 }, "start": "2026-07-01", "end": "2026-12-15" } ] },
              { "name": "P. Bosschaart", "firstname": "Pascal", "career": [ { "team": { "id": 209 }, "start": "2026-12-16", "end": null } ] } ] }
            """);

        var record = ApiFootballOddsProvider.ParseCoachRecord(doc.RootElement, 209);

        Assert.Equal("Pascal Bosschaart", record.Current);
        Assert.Equal(new DateOnly(2026, 12, 16), record.CurrentSince);
        Assert.Equal(["Giovanni van Bronckhorst"], record.Former);
    }

    [Theory]
    [InlineData("O. Buruk", "Okan", "Okan Buruk")]
    [InlineData("J. Mourinho", "José Mário", "José Mourinho")]          // Uzun resmi ad yerine yalnızca ilk ad
    [InlineData("İ. Palut", "İlhan", "İlhan Palut")]
    [InlineData("Pep Guardiola", "Josep", "Pep Guardiola")]             // Kısaltma değil: olduğu gibi
    [InlineData("O. Buruk", "Ahmet", "O. Buruk")]                       // Baş harf uyuşmuyor: dokunma
    [InlineData("O. Buruk", null, "O. Buruk")]                          // firstname yok
    [InlineData("  ", "Okan", null)]
    public void CoachName_ExpandsOnlyTheInitial(string? name, string? firstName, string? expected) =>
        Assert.Equal(expected, ApiFootballOddsProvider.CoachName(name, firstName));

    [Theory]
    [InlineData("Halil Umut Meler, Turkey", "tr")]
    [InlineData("Anthony Taylor, England", "gb-eng")]
    [InlineData("Halil Umut Meler", null)]          // Ülke eki yok
    [InlineData("X Y, Atlantis", null)]             // Tanınmayan ülke
    public void ParseRefereeCountry_MapsCountrySuffixToFlagCode(string referee, string? expected)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { referee }));
        Assert.Equal(expected, ApiFootballOddsProvider.ParseRefereeCountry(doc.RootElement));
    }

    // Önbellekteki eski tahminde kısaltılmış ad kaldıysa gösterilirken yeniden okunur (ForecastService.WithFullCoachNamesAsync).
    [Theory]
    [InlineData("O. Buruk", true)]
    [InlineData("İ. Palut", true)]
    [InlineData("Okan Buruk", false)]
    [InlineData("Recep Uçar", false)]
    [InlineData(null, false)]
    public void IsAbbreviated_DetectsInitialPlusSurname(string? name, bool expected) =>
        Assert.Equal(expected, MatchForecast.Api.Services.Forecast.ForecastService.IsAbbreviated(name));

    // ---- Resmi 11 (/fixtures/lineups) ----

    [Fact]
    public void ParseLineups_ReadsOfficialStartingElevens_AndSkipsIncomplete()
    {
        var eleven = string.Join(",", Enumerable.Range(1, 11).Select(i =>
            $$"""{ "player": { "id": {{100 + i}}, "name": "Oyuncu {{i}}", "number": {{i}}, "pos": "{{(i == 1 ? "G" : i <= 5 ? "D" : i <= 9 ? "M" : "F")}}" } }"""));
        using var doc = JsonDocument.Parse($$"""
            { "response": [
              { "team": { "name": "Galatasaray" }, "coach": { "name": "O. Buruk" }, "formation": "4-4-2", "startXI": [ {{eleven}} ],
                "substitutes": [ { "player": { "id": 201, "name": "Yedek 1", "number": 12, "pos": "G" } }, { "player": { "id": 202, "name": "Yedek 2", "number": 17, "pos": "F" } } ] },
              { "team": { "name": "Fenerbahce" }, "formation": "4-2-3-1", "startXI": [ { "player": { "id": 1, "name": "Tek" } } ] } ] }
            """);

        var lineup = Assert.Single(ApiFootballOddsProvider.ParseLineups(doc.RootElement));

        Assert.Equal(("Galatasaray", "4-4-2", TeamLineup.Official, "O. Buruk"), (lineup.Team, lineup.Formation, lineup.Kind, lineup.Coach));
        Assert.Equal(11, lineup.Players.Count);
        Assert.Equal((SquadPlayer.Goalkeeper, 1, "https://media.api-sports.io/football/players/101.png"),
            (lineup.Players[0].Position, lineup.Players[0].Number, lineup.Players[0].Photo));
        Assert.Equal(SquadPlayer.Attacker, lineup.Players[10].Position);
        Assert.Equal("Yedek 1, Yedek 2", string.Join(", ", lineup.Substitutes!.Select(p => p.Name)));
        Assert.Equal((SquadPlayer.Attacker, 17), (lineup.Substitutes![1].Position, lineup.Substitutes[1].Number));
    }

    // ---- Muhtemel 11 (Gemini araması) ----

    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();

    private static string Names(string prefix, int count = 11) =>
        string.Join(",", Enumerable.Range(1, count).Select(i => $"\"{prefix} {i}\""));

    [Fact]
    public void ParseProbableLineups_KeepsFullElevens_EnrichesFromSquad_AndDropsContradictions()
    {
        var squads = new Dictionary<string, IReadOnlyList<SquadPlayer>>
        {
            ["Galatasaray"] = [new SquadPlayer(501, "G. Oyuncu 1", SquadPlayer.Goalkeeper, 1, "https://media.api-sports.io/football/players/501.png")]
        };
        var raw = Json($$"""
            [ { "team": "Galatasaray", "formation": "4-2-3-1", "players": [ {{Names("Gs Oyuncu")}} ] },
              { "team": "Fenerbahce", "formation": "4-4-2", "players": [ {{Names("Fb Oyuncu")}} ] },
              { "team": "Başka Takım", "players": [ {{Names("X")}} ] } ]
            """);
        // Fenerbahçe'nin 11'inde cezalı listesindeki oyuncu var: model kendiyle çelişiyor, o 11 atılır.
        var absences = new[] { new TeamAbsence("Fenerbahce", "Fb Oyuncu 3", TeamAbsence.Suspended, LocalizedText.Of("Kırmızı kart", null)) };

        var lineups = GeminiAbsenceResearcher.ParseLineups(raw, Match, squads, absences);

        var gs = Assert.Single(lineups);
        Assert.Equal(("Galatasaray", "4-2-3-1", TeamLineup.Probable), (gs.Team, gs.Formation, gs.Kind));
        Assert.Equal((501, 1, SquadPlayer.Goalkeeper), (gs.Players[0].PlayerId, gs.Players[0].Number, gs.Players[0].Position));
        Assert.Null(gs.Players[1].PlayerId);
    }

    [Fact]
    public void ParseProbableLineups_DropsTeamsWithoutElevenPlayers()
    {
        var raw = Json($$"""[ { "team": "Galatasaray", "formation": "4-2-3-1", "players": [ {{Names("Gs", 10)}} ] } ]""");

        Assert.Empty(GeminiAbsenceResearcher.ParseLineups(raw, Match, new Dictionary<string, IReadOnlyList<SquadPlayer>>()));
    }

    [Theory]
    [InlineData("4-2-3-1", "4-2-3-1")]
    [InlineData(" 3-5-2 ", "3-5-2")]
    [InlineData("4-4-3", null)]   // Toplam 11
    [InlineData("442", null)]
    [InlineData(null, null)]
    public void NormalizeFormation_AcceptsOnlyTenOutfieldPlayers(string? input, string? expected) =>
        Assert.Equal(expected, GeminiAbsenceResearcher.NormalizeFormation(input));

    // ---- İlk 11 ve eksik oyuncu mevkisi ----

    [Fact]
    public void Prompt_IncludesLineups_AndAbsentPlayerPosition_WithoutPpda()
    {
        var lineup = new TeamLineup("Galatasaray", "4-2-3-1",
            Enumerable.Range(1, 11).Select(i => new LineupPlayer($"Gs {i}")).ToList(), TeamLineup.Probable);
        var report = new AbsenceReport(AbsenceReport.Ready,
            [new TeamAbsence("Fenerbahce", "E. Dzeko", TeamAbsence.Injured, LocalizedText.Of("Kas", null), Position: SquadPlayer.Attacker)],
            [], DateTimeOffset.Now,
            Form: [new TeamForm("Galatasaray", "WWDLW", null, null, null, null)],
            Lineups: [lineup]);

        var prompt = ForecastPrompt.BuildUser(Match, report);

        Assert.DoesNotContain("PPDA", prompt);
        Assert.DoesNotContain("xG", prompt);
        Assert.Contains("- Galatasaray (muhtemel, 4-2-3-1): Gs 1, Gs 2", prompt);
        Assert.Contains("E. Dzeko (forvet, sakat, Kas)", prompt);

        // Resmi 11 verilirse muhtemel yerine o yazılır.
        var official = lineup with { Kind = TeamLineup.Official };
        Assert.Contains("- Galatasaray (resmi, 4-2-3-1)", ForecastPrompt.BuildUser(Match, report, [official]));
    }

    // ---- Maç öncesi yenileme ----

    [Theory]
    [InlineData(46, "NS", false)]  // Henüz erken
    [InlineData(45, "NS", true)]
    [InlineData(30, "NS", true)]   // Kesinti sonrası geç kalınmış: hâlâ anlamlı
    [InlineData(4, "NS", false)]   // Çok geç
    [InlineData(30, "PST", false)] // Ertelendi
    [InlineData(30, "1H", false)]
    public void PreMatch_IsDue_OnlyInsideTheWindow(int minutesLeft, string status, bool expected)
    {
        var now = DateTimeOffset.Now;
        var match = Match with { Kickoff = now.AddMinutes(minutesLeft), Status = status };

        Assert.Equal(expected, PreMatchRefreshJob.IsDue(match, now, 45));
    }

    [Theory]
    [InlineData(60, false)] // İlk bakış
    [InlineData(31, false)]
    [InlineData(30, true)]  // Son bakış: yoksa yenileme yok
    [InlineData(10, true)]  // Kesinti sonrası geç kalınmış: tek (son) bakış
    public void PreMatch_LastLineupCheck_At30Minutes(int minutesLeft, bool expected)
    {
        var now = DateTimeOffset.Now;
        var match = Match with { Kickoff = now.AddMinutes(minutesLeft) };

        Assert.Equal(expected, PreMatchRefreshJob.IsLastLineupCheck(match, now));
    }

    // ---- İş geçmişi (job_runs) ----

    [Fact]
    public async Task JobRunStore_KeepsRunsPerJob_NewestFirst()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AppDbContext(options);
        var store = new JobRunStore(db, NullLogger<JobRunStore>.Instance);
        var t0 = DateTimeOffset.Now.AddDays(-2);
        for (var i = 0; i < 5; i++)
            await store.AddAsync(JobRunNames.DailyForecasts, new DailyForecastRunResponse(t0.AddHours(i), t0.AddHours(i).AddMinutes(3),
                i == 4, i == 4 ? "root" : null, 7, 7 - i % 2, 0, i == 3 ? ["A – B"] : []));
        await store.AddAsync(JobRunNames.PreMatch, new DailyForecastRunResponse(t0, t0, true, null, 2, 2, 0, []));

        var recent = await store.RecentAsync(JobRunNames.DailyForecasts, 3, CancellationToken.None);

        Assert.Equal(3, recent.Count);
        Assert.Equal("root", recent[0].TriggeredBy);
        Assert.Equal(t0.AddHours(4).ToUnixTimeSeconds(), recent[0].StartedAt.ToUnixTimeSeconds());
        Assert.Equal(new[] { "A – B" }, recent[1].Failed);
        Assert.Single(await store.RecentAsync(JobRunNames.PreMatch, 5, CancellationToken.None));
    }

    // "Günün popüler maçları": o günün SON gece analizi çalışmasındaki maçlar; önceki çalışmalar ve maç öncesi işi sayılmaz.
    [Fact]
    public async Task JobRunStore_LatestPicked_UsesLastDailyRunOfThatDay()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AppDbContext(options);
        var store = new JobRunStore(db, NullLogger<JobRunStore>.Instance);
        var tr = TimeSpan.FromHours(3);
        DailyForecastRunResponse Run(DateTimeOffset at, params int[] ids) => new(at, at.AddMinutes(5), false, null, ids.Length, ids.Length, 0, [], ids);

        await store.AddAsync(JobRunNames.DailyForecasts, Run(new DateTimeOffset(2026, 12, 2, 0, 15, 0, tr), 1, 2));
        await store.AddAsync(JobRunNames.DailyForecasts, Run(new DateTimeOffset(2026, 12, 3, 0, 15, 0, tr), 3, 4, 5));
        await store.AddAsync(JobRunNames.DailyForecasts, Run(new DateTimeOffset(2026, 12, 3, 12, 0, 0, tr), 6, 7));
        await store.AddAsync(JobRunNames.PreMatch, Run(new DateTimeOffset(2026, 12, 3, 18, 0, 0, tr), 8));

        Assert.Equal(new[] { 6, 7 }, await store.LatestPickedAsync(new DateOnly(2026, 12, 3), CancellationToken.None));
        Assert.Equal(new[] { 1, 2 }, await store.LatestPickedAsync(new DateOnly(2026, 12, 2), CancellationToken.None));
        Assert.Empty(await store.LatestPickedAsync(new DateOnly(2026, 12, 4), CancellationToken.None));

        // 23:45 çalışması ertesi günün seçimidir (MatchDay): 3 Aralık'ın listesi 00:00'a kadar değişmez.
        await store.AddAsync(JobRunNames.DailyForecasts, Run(new DateTimeOffset(2026, 12, 3, 23, 45, 0, tr), 9, 10));
        Assert.Equal(new[] { 6, 7 }, await store.LatestPickedAsync(new DateOnly(2026, 12, 3), CancellationToken.None));
        Assert.Equal(new[] { 9, 10 }, await store.LatestPickedAsync(new DateOnly(2026, 12, 4), CancellationToken.None));
    }

    // Hedef gün: 23:00'ten sonra ertesi gün, öncesinde bugün.
    [Theory]
    [InlineData(23, 45, 9)]
    [InlineData(23, 0, 9)]
    [InlineData(22, 59, 8)]
    [InlineData(0, 45, 8)]
    [InlineData(15, 0, 8)]
    public void MatchDay_Target_SwitchesToNextDayOneHourBeforeMidnight(int hour, int minute, int expectedDay)
    {
        var now = new DateTimeOffset(2026, 12, 8, hour, minute, 0, TimeSpan.FromHours(3));
        Assert.Equal(new DateOnly(2026, 12, expectedDay), MatchDay.Target(now));
    }
}
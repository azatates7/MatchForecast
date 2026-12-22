using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Eksik oyuncu bloğu: maç günü takım bazında listelenir; öncesinde/başarısızlıkta model bunu açıkça bilir (uydurmasın diye).
public class ForecastPromptTests
{
    private static readonly MatchSummary Match = new(1, DateTimeOffset.Now, "Süper Lig", "Turkey", "Galatasaray", "Fenerbahce", "NS");

    // Prompt satırları. Satır bazında tam (ordinal) eşleşme: kültüre duyarlı alt-metin aramasından etkilenmez, başarısız olursa xUnit tüm satırları yazdırır (hangi satırın farklı olduğu görünür).
    private static string[] Lines(string prompt) => prompt.Split('\n', StringSplitOptions.TrimEntries);

    [Fact]
    public void BuildUser_WritesGoalBaseline_WithAllowedDeviation()
    {
        var prompt = ForecastPrompt.BuildUser(Match, goalBaseline: new GoalBaseline(1.85, 0.92, 1.52, 1.18, 118), maxDeviation: 0.2);

        Assert.Contains("Veriye dayalı gol beklentisi (bu sezonun iç saha / deplasman ortalamaları; lig ortalaması ev 1,52, deplasman 1,18 gol, 118 maç): " +
                        "Galatasaray 1,85, Fenerbahce 0,92. En fazla %20 sapabilir.", Lines(prompt));
        Assert.DoesNotContain(Lines(ForecastPrompt.BuildUser(Match)), l => l.StartsWith("Veriye dayalı", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildUser_WritesOfficialSubstitutes_UnderStartingEleven()
    {
        // Maç kadrosu = resmi 11 + yedekler; yedek satırı yalnızca resmi kadroda yazılır.
        var xi = Enumerable.Range(1, 11).Select(i => new LineupPlayer($"Oyuncu {i}")).ToList();
        var lineups = new[]
        {
            new TeamLineup("Galatasaray", "4-2-3-1", xi, TeamLineup.Official, Substitutes: [new LineupPlayer("Yedek A"), new LineupPlayer("Yedek B")]),
            new TeamLineup("Fenerbahce", null, xi, TeamLineup.Official)
        };

        var lines = Lines(ForecastPrompt.BuildUser(Match, officialLineups: lineups));

        Assert.Contains("Yedekler: Yedek A, Yedek B", lines);
        Assert.Single(lines, l => l.StartsWith("Yedekler:", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildUser_ListsAbsencesPerTeam_WithStatus()
    {
        var report = new AbsenceReport(AbsenceReport.Ready,
        [
            new TeamAbsence("Galatasaray", "M. Icardi", TeamAbsence.Injured, LocalizedText.Of("Diz sakatlığı", "Knee injury")),
            new TeamAbsence("Galatasaray", "L. Torreira", TeamAbsence.Doubtful, LocalizedText.Of("Kas ağrısı", "Muscle pain")),
            new TeamAbsence("Fenerbahce", "F. Kadıoğlu", TeamAbsence.Suspended, LocalizedText.Of("Sarı kart cezası", "Yellow card ban")),
            new TeamAbsence("Fenerbahce", "E. Džeko", TeamAbsence.NotInSquad, LocalizedText.Of("Kadro dışı", "Left out"))
        ], [], DateTimeOffset.Now);

        var prompt = ForecastPrompt.BuildUser(Match, report);

        Assert.Contains("- Galatasaray: M. Icardi (sakat, Diz sakatlığı); L. Torreira (şüpheli, Kas ağrısı)", Lines(prompt));
        Assert.Contains("- Fenerbahce: F. Kadıoğlu (cezalı, Sarı kart cezası); E. Džeko (kadroda yok, Kadro dışı)", Lines(prompt));
    }

    [Fact]
    public void BuildUser_SaysNoAnnouncedAbsences_ForEmptyReadyReport()
    {
        var prompt = ForecastPrompt.BuildUser(Match, new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now));

        Assert.Contains("- Galatasaray: açıklanan eksik yok", Lines(prompt));
        Assert.Contains("- Fenerbahce: açıklanan eksik yok", Lines(prompt));
    }

    [Fact]
    public void BuildUser_SaysPending_BeforeMatchDay()
    {
        var prompt = ForecastPrompt.BuildUser(Match, AbsenceReport.PendingReport());

        Assert.Contains("Eksik oyuncular: henüz netleşmedi (maç günü açıklanır).", Lines(prompt));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BuildUser_SaysUnavailable_WhenNoData(bool nullReport)
    {
        var prompt = ForecastPrompt.BuildUser(Match, nullReport ? null : AbsenceReport.UnavailableReport());

        Assert.Contains("Eksik oyuncular: bilgi alınamadı.", Lines(prompt));
        Assert.DoesNotContain(Lines(prompt), l => l.Contains("açıklanan eksik yok", StringComparison.Ordinal));
    }

    // ---------- Hakem ----------

    [Fact]
    public void BuildUser_AddsRefereeLine_WhenStatsWereFound()
    {
        var referee = new RefereeInfo("Halil Umut Meler", 12, 4.8, 0.2, 0.25, null,
            LocalizedText.Of("Sert müdahaleye hızlı kart gösterir.", "Quick to book hard tackles."), RefereeInfo.Balanced);
        var report = new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, referee);

        var prompt = ForecastPrompt.BuildUser(Match, report);

        // Faul bilinmiyor => yazılmaz; tarzın sonundaki nokta çiftlenmez.
        Assert.Contains("Hakem: Halil Umut Meler — maç başına 4,8 sarı, 0,2 kırmızı, 0,25 penaltı (12 maç). Tarz: Sert müdahaleye hızlı kart gösterir.", Lines(prompt));
    }

    [Fact]
    public void BuildUser_OmitsReferee_WhenNotFoundOrOnlyNameKnown()
    {
        var nameOnly = new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now,
            new RefereeInfo("Halil Umut Meler", null, null, null, null, null, null, null));

        Assert.DoesNotContain("Hakem", ForecastPrompt.BuildUser(Match, nameOnly));
        Assert.DoesNotContain("Hakem", ForecastPrompt.BuildUser(Match, new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now)));
    }

    [Fact]
    public void BuildUser_WritesSquadValue_InMillionEuros_OnlyForUefa()
    {
        var form = new[] { new TeamForm("Galatasaray", "WWDLW", null, null, null, null, SquadValueEur: 312_500_000) };
        var report = new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, null, form);
        var uefa = Match with { League = "UEFA Champions League", Country = "World" };

        Assert.Contains("- Galatasaray: son 5 maç (en yeni önce) G G B M G; kadro piyasa değeri 312,5 milyon €.", Lines(ForecastPrompt.BuildUser(uefa, report)));
        Assert.Contains("- Galatasaray: son 5 maç (en yeni önce) G G B M G.", Lines(ForecastPrompt.BuildUser(Match, report)));
    }

    [Fact]
    public void BuildUser_WritesFormLines_WithVenue_AndOnlyKnownFields()
    {
        var form = new[]
        {
            new TeamForm("Galatasaray", "WWDLW", 2, 8, 2.3, 0.8),
            new TeamForm("Fenerbahce", null, 3, null, 1.6, null)
        };
        var prompt = ForecastPrompt.BuildUser(Match, new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, null, form));

        Assert.Contains("Form (bu sezon, API-Football):", Lines(prompt));
        Assert.Contains("- Galatasaray: son 5 maç (en yeni önce) G G B M G; ligde 2. sıra; iç sahada maç başına 2,3 gol attı, 0,8 yedi (8 maç).", Lines(prompt));
        Assert.Contains("- Fenerbahce: ligde 3. sıra; deplasmanda maç başına 1,6 gol attı.", Lines(prompt));
    }

    // Son 5 maç API'den rakip ve skorla geldiyse harf dizisi yerine maç maç yazılır; başka turnuvanın maçında turnuva adı eklenir.
    [Fact]
    public void BuildUser_WritesRecentMatches_WithOpponentAndScore()
    {
        TeamRecentMatch R(string result, string opp, bool home, int gf, int ga, string comp = "Süper Lig") =>
            new(DateTimeOffset.Now, comp, result, 0, opp, home, gf, ga);
        var form = new[]
        {
            new TeamForm("Galatasaray", "WD", 2, null, null, null,
                Recent: [R("W", "Samsunspor", true, 3, 1), R("D", "Ajax", false, 2, 2, "UEFA Champions League")])
        };

        var prompt = ForecastPrompt.BuildUser(Match, new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, null, form));

        Assert.Contains("- Galatasaray: son 2 maç (en yeni önce) G 3-1 Samsunspor (iç saha), B 2-2 Ajax (deplasman, UEFA Champions League); ligde 2. sıra.",
            Lines(prompt));
    }

    // Turnuva aşaması, eleme turunda ilk maç (gerçek ev sahibi önce) ve puan durumundaki hedefler yazılır.
    [Fact]
    public void BuildUser_WritesStage_FirstLeg_AndTableGoals()
    {
        var match = Match with { League = "UEFA Europa League", Round = "Round of 16" };
        var leg = new TeamRecentMatch(match.Kickoff.AddDays(-7), "UEFA Europa League", "L", 0, "Fenerbahce", false, 1, 2);
        var form = new[]
        {
            new TeamForm("Galatasaray", null, null, null, null, null, PreviousMeeting: leg, Points: 38, Played: 15, PointsToLeader: 0,
                RelegationMargin: 21, Zone: "Promotion - Champions League"),
            new TeamForm("Fenerbahce", null, null, null, null, null, Points: 12, Played: 15, PointsToLeader: 26, RelegationMargin: -2)
        };

        var lines = Lines(ForecastPrompt.BuildUser(match, new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, null, form)));

        Assert.Contains("Turnuva aşaması: Round of 16.", lines);
        Assert.Contains("Önceki karşılaşma (aynı turnuva, ilk maç, 7 gün önce): Fenerbahce 2-1 Galatasaray.", lines);
        Assert.Contains("- Galatasaray: 15 maçta 38 puan; lider; küme düşme bölgesinin 21 puan üstünde; tablodaki bölge: Promotion - Champions League.", lines);
        Assert.Contains("- Fenerbahce: 15 maçta 12 puan; lidere 26 puan geride; küme düşme bölgesinde, güvenli sıranın 2 puan gerisinde.", lines);
    }

    [Fact]
    public void BuildUser_OmitsFormSection_WhenNotFound()
    {
        Assert.DoesNotContain("Form (", ForecastPrompt.BuildUser(Match, new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now)));
        Assert.DoesNotContain("Form (", ForecastPrompt.BuildUser(Match, new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, null, [])));
    }

    [Fact]
    public void BuildUser_WritesRestDays_ComputedInCode()
    {
        var day = DateOnly.FromDateTime(Match.Kickoff.ToLocalTime().DateTime);
        var form = new[]
        {
            new TeamForm("Galatasaray", null, null, null, null, null, day.AddDays(-3), "UEFA Avrupa Ligi"),
            new TeamForm("Fenerbahce", "WWDLW", null, null, null, null, day.AddDays(-7))
        };
        var lines = Lines(ForecastPrompt.BuildUser(Match, new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, null, form)));

        Assert.Contains("Dinlenme (son resmi maçtan bu maça): Galatasaray 3 gün (önceki maç: UEFA Avrupa Ligi); Fenerbahce 7 gün.", lines);
        // Yalnızca dinlenme bilgisi olan takım form bölümüne girmez (eksik oyuncular bölümünde adı geçmesi normal).
        var formSection = lines
            .SkipWhile(l => l != "Form (bu sezon, API-Football):")
            .Skip(1)
            .TakeWhile(l => l.Length > 0)
            .ToList();
        Assert.Equal(new[] { "- Fenerbahce: son 5 maç (en yeni önce) G G B M G." }, formSection);
    }

    [Fact]
    public void BuildUser_OmitsRestLine_WhenNoDates()
    {
        var form = new[] { new TeamForm("Galatasaray", "WWDLW", 2, null, null, null) };
        var prompt = ForecastPrompt.BuildUser(Match, new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, null, form));

        Assert.DoesNotContain("Dinlenme", prompt);
    }

    [Fact]
    public void BuildUser_MarksPreliminaryAbsences()
    {
        var report = new AbsenceReport(AbsenceReport.Preliminary,
            [new TeamAbsence("Galatasaray", "M. Icardi", TeamAbsence.Injured, new("Diz sakatlığı", "Knee"))], [], DateTimeOffset.Now);
        var lines = Lines(ForecastPrompt.BuildUser(Match, report));

        Assert.Contains("Eksik oyuncular (ön bilgi: şu ana kadar açıklananlar; maç günü kesinleşir):", lines);
        Assert.Contains("- Galatasaray: M. Icardi (sakat, Diz sakatlığı)", lines);
        Assert.Contains("- Fenerbahce: açıklanan eksik yok", lines);
    }

    // Sonraki maç ve rotasyon kodda hesaplanıp ayrı satırlara yazılır; bilgisi olmayan takım yazılmaz.
    [Fact]
    public void BuildUser_WritesNextMatchAndRotation()
    {
        var kickoff = new DateTimeOffset(2026, 12, 10, 21, 0, 0, TimeSpan.FromHours(1));
        var match = Match with { Kickoff = kickoff, HomeTeam = "AC Milan", AwayTeam = "Sunderland" };
        var form = new[]
        {
            new TeamForm("AC Milan", "WLWLW", null, null, null, null, RestedRegulars: []),
            new TeamForm("Sunderland", "WDWDL", null, null, null, null,
                NextMatch: new TeamNextMatch(kickoff.AddDays(3), "Premier League", 9, "Newcastle", false),
                RestedRegulars: ["Robin Roefs", "Granit Xhaka"]),
        };
        var lines = Lines(ForecastPrompt.BuildUser(match, new AbsenceReport(AbsenceReport.Ready, [], [], DateTimeOffset.Now, null, form)));

        Assert.Contains("Sonraki maç (bu maçtan sonra): Sunderland 3 gün sonra Premier League, rakip Newcastle (deplasman).", lines);
        Assert.Contains("Rotasyon (resmi 11'de olmayan düzenli ilk 11 oyuncuları; sakat ya da cezalı değil): AC Milan yok; Sunderland 2 oyuncu (Robin Roefs, Granit Xhaka).", lines);
    }
}
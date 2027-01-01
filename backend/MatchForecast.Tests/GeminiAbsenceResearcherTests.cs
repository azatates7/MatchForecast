using System.Net;
using System.Text.Json;
using System.Text;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.AI;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Tests;

// Maç günü kuralı, Google araması isteği, cevabın ayrıştırılması (takım eşleme, durum normalizasyonu, kaynaklar), kullanım kaydı (token ve arama sayısı) ve fail-open.
public class GeminiAbsenceResearcherTests
{
    private static MatchSummary Match(DateTimeOffset kickoff) =>
        new(1636402, kickoff, "UEFA Europa Conference League", "World", "CSKA Sofia", "Trabzonspor", "NS");

    private const string GroundedResponse = """
        {
          "candidates": [{
            "content": { "parts": [ { "text": "```json\n{\"players\":[{\"team\":\"Trabzonspor\",\"player\":\"Okay Yokuşlu\",\"status\":\"Injured\",\"reason\":\"Darbe\",\"reasonEn\":\"Knock\"},{\"team\":\"Trabzonspor A.Ş.\",\"player\":\"Umut Nayir\",\"status\":\"NotInSquad\",\"reason\":\"UEFA listesinde yok\",\"reasonEn\":\"Not in UEFA list\"},{\"team\":\"CSKA Sofia\",\"player\":\"X. Player\",\"status\":\"maybe\",\"reason\":\"Belirsiz\"},{\"team\":\"Başka Takım\",\"player\":\"Y\",\"status\":\"Injured\"},{\"team\":\"Trabzonspor\",\"player\":\"okay yokuşlu\",\"status\":\"Injured\"}]}\n```" } ] },
            "groundingMetadata": { "webSearchQueries": ["Trabzonspor sakat", "CSKA Sofia eksik", "", "trabzonspor sakat"], "groundingChunks": [
              { "web": { "uri": "https://vertexaisearch.example/a", "title": "trabzonspor.org.tr" } },
              { "web": { "uri": "https://vertexaisearch.example/b", "title": "uefa.com" } },
              { "web": { "uri": "https://vertexaisearch.example/c", "title": "trabzonspor.org.tr" } } ] }
          }],
          "usageMetadata": { "promptTokenCount": 400, "toolUsePromptTokenCount": 600, "candidatesTokenCount": 150, "thoughtsTokenCount": 50 }
        }
        """;

    // groundingChunks yok (Gemini bazen göndermiyor); kaynaklar modelin JSON'undan alınır.
    private const string ResponseWithModelSources = """
        {
          "candidates": [{
            "content": { "parts": [ { "text": "{\"players\":[],\"sources\":[{\"title\":\"Kulüp\",\"url\":\"https://club.example/news\"},{\"title\":\"Uydurma\",\"url\":\"https://club.example/missing\"},{\"title\":\"Kulüp\",\"url\":\"https://club.example/news\"}]}" } ] }
          }]
        }
        """;

    private readonly Mock<IAiUsageStore> _usage = new();
    private readonly Mock<ISourceLinkChecker> _links = new();
    private readonly Mock<IOddsProvider> _squads = new();
    private readonly Mock<IPublishedScoreChecker> _published = new();

    public GeminiAbsenceResearcherTests()
    {
        // Adresinde "missing" geçen kaynak açılamıyor sayılır.
        _links.Setup(x => x.FilterReachableAsync(It.IsAny<IReadOnlyList<AbsenceSource>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<AbsenceSource> s, CancellationToken _) => (IReadOnlyList<AbsenceSource>)s.Where(x => !x.Url.Contains("missing")).ToList());
    }

    private (GeminiAbsenceResearcher Researcher, List<string> Bodies) Create(
        Func<HttpResponseMessage> responder, bool enabled = true, string apiKey = "test-key", int preliminaryDaysAhead = 1,
        AbsenceNews? news = null)
    {
        var bodies = new List<string>();
        var http = new HttpClient(new StubHandler(responder, bodies)) { BaseAddress = new Uri("https://gemini.test/v1beta/") };
        var ai = new AiOptions();
        ai.Gemini.ApiKey = apiKey;
        ai.Gemini.Model = "gemini-test";
        var researcher = new GeminiAbsenceResearcher(http, new InMemoryRedisCacheService(), Options.Create(ai),
            Options.Create(new AbsencesOptions { Enabled = enabled, CacheMinutes = 240, PreliminaryDaysAhead = preliminaryDaysAhead }), _usage.Object, _links.Object,
            _squads.Object, NullLogger<GeminiAbsenceResearcher>.Instance, new FixedTime(TodayNoon), _published.Object, news);

        return (researcher, bodies);
    }

    /*
     * Araştırıcının saati bugün 12:00'ye sabit (testlerin maç saatleri DateTime.Now'a göre). Sistem saati kullanılsaydı testler 23:00–24:00 arasında kırılırdı: maç günü bir saat önce başlar (MatchDay.Lead), "yarın" maç günü, "2 gün sonra" 1 gün sayılır.
     */
    private static DateTimeOffset TodayNoon => new(DateTime.Now.Date.AddHours(12));

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>
    /// Yapay zeka skorları yalnızca haberi çıkan maçta istenir; doğrulananlar rapora girer ve önbellekten okununca kalır.
    /// </summary>
    [Fact]
    public async Task PublishedScores_AreSearchedOnlyForBigTurkishMatches()
    {
        var score = new AiScore(AiScore.Gpt, 2, 1, "Haber", "https://haber.example/derbi");
        _published.Setup(p => p.VerifyAsync(It.IsAny<MatchSummary>(), It.IsAny<IReadOnlyList<PublishedScoreClaim>>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([score]);
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse));
        var match = Match(TodayNoon.AddHours(8)) with { LeagueId = 203 };

        var report = await researcher.GetAsync(match, CancellationToken.None);
        var cached = await researcher.GetAsync(match, CancellationToken.None);
        var foreign = await researcher.GetAsync(match with { Id = 5, LeagueId = 848 }, CancellationToken.None);

        Assert.Equal([score], report.AiScores);
        Assert.Equal([score], cached.AiScores);
        Assert.Null(foreign.AiScores);
        Assert.Contains("aiScores", bodies[0]);
        Assert.DoesNotContain("aiScores", bodies[1]);
        _published.Verify(p => p.VerifyAsync(match, It.IsAny<IReadOnlyList<PublishedScoreClaim>>(),
            It.Is<IReadOnlyList<string>>(u => u.Count == 3 && u[0] == "https://vertexaisearch.example/a"), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Penaltı yalnızca oyuncu istatistiğinde olmayan takım için, aynı istekte sorulur.
    /// </summary>
    [Fact]
    public async Task Penalties_AreAskedOnlyForTeamsWithoutThem()
    {
        PlayerSeasonStats Player(int? scored) => new(1, "Oyuncu", 10, 10, 900, 5, 1, null, PenaltiesScored: scored);
        _squads.Setup(s => s.GetPlayerSeasonStatsAsync(1, 2026, It.IsAny<CancellationToken>())).ReturnsAsync([Player(null)]);
        _squads.Setup(s => s.GetPlayerSeasonStatsAsync(2, 2026, It.IsAny<CancellationToken>())).ReturnsAsync([Player(0)]);
        var match = Match(TodayNoon.AddHours(8)) with { HomeTeamId = 1, AwayTeamId = 2, Season = 2026 };
        var answer = JsonSerializer.Serialize(new { players = Array.Empty<object>(), penalties = new[] { new { team = match.HomeTeam, scored = 4, missed = 1, taker = "Mauro Icardi", takerGoals = 3 } } });
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK,
            JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text = answer } } } } } })));

        var report = await researcher.GetAsync(match, CancellationToken.None);
        await researcher.GetAsync(match with { Id = 5, HomeTeamId = 2 }, CancellationToken.None);

        Assert.Equal([new TeamPenalties(match.HomeTeam, 4, 1, "Mauro Icardi", 3)], report.Penalties);
        Assert.Equal(2, bodies.Count);
        Assert.Contains("takerGoals", bodies[0]);
        Assert.DoesNotContain("takerGoals", bodies[1]);
    }

    [Fact]
    public void Penalties_InconsistentRowsAreDropped()
    {
        using var doc = JsonDocument.Parse("""
            [ { "team": "Ev", "scored": 2, "missed": null, "taker": "A. Oyuncu", "takerGoals": 5 }, { "team": "Ev", "scored": 9 },
              { "team": "Başka", "scored": 3 }, { "team": "Dep", "scored": null, "missed": 1 }, { "team": "Dep", "scored": 400 }, "x" ]
            """);

        Assert.Equal([new TeamPenalties("Ev", 2, null, "A. Oyuncu", null)], PenaltyResearch.Parse(doc.RootElement, t => t is "Ev" or "Dep" ? t : null));
        Assert.Empty(PenaltyResearch.Parse(null, t => t));
        Assert.Equal("", PenaltyResearch.Prompt([]));
    }

    /// <summary>
    /// Bu maçın API listesi yoksa son lig maçının sakatları şüpheli yazılır; cezalılar ve sonradan kadroya girenler alınmaz.
    /// </summary>
    [Fact]
    public async Task InjuriesOfLastLeagueMatch_AreDoubtful_WhenFixtureHasNoList()
    {
        var match = Match(TodayNoon.AddHours(8)) with { HomeTeamId = 1, AwayTeamId = 2 };
        TeamRecentMatch Recent(int fixture, int daysAgo, bool league) => new(match.Kickoff.AddDays(-daysAgo), "X", "W", fixture, IsLeague: league);
        _squads.Setup(s => s.GetRecentMatchesAsync(2, It.IsAny<CancellationToken>())).ReturnsAsync([Recent(10, 7, true), Recent(11, 3, false), Recent(9, 14, true)]);
        _squads.Setup(s => s.GetInjuriesAsync(10, It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new FixtureInjury(2, 501, "E. Agbadou", FixtureInjury.Missing, "Ankle Injury"), new FixtureInjury(2, 502, "A. Dönen", FixtureInjury.Missing, "Knee Injury"),
            new FixtureInjury(2, 503, "C. Cezalı", FixtureInjury.Missing, "Yellow Cards"), new FixtureInjury(9, 504, "R. Rakip", FixtureInjury.Missing, "Knee Injury")
        ]);
        _squads.Setup(s => s.GetFinishedLineupsAsync(11, It.IsAny<CancellationToken>())).ReturnsAsync(
            [new TeamLineup("Trabzonspor", null, [], TeamLineup.Official, Substitutes: [new LineupPlayer("A. Dönen", null, null, 502, null)])]);
        var (researcher, _) = Create(() => Json(HttpStatusCode.OK, GroundedResponse));

        var carried = (await researcher.GetAsync(match, CancellationToken.None)).Players.Where(p => p.Reason.Tr.Contains("son lig")).ToList();

        var only = Assert.Single(carried);
        Assert.Equal(("E. Agbadou", TeamAbsence.Doubtful, "Ayak bileği sakatlığı; son lig maçında yoktu"), (only.Player, only.Status, only.Reason.Tr));

        // Bu maçın kendi listesi varsa taşınmaz.
        _squads.Setup(s => s.GetInjuriesAsync(match.Id, It.IsAny<CancellationToken>())).ReturnsAsync([new FixtureInjury(2, 505, "B. Yeni", FixtureInjury.Missing, "Knee Injury")]);
        var (other, _) = Create(() => Json(HttpStatusCode.OK, GroundedResponse));

        Assert.DoesNotContain((await other.GetAsync(match, CancellationToken.None)).Players, p => p.Player == "E. Agbadou");
    }

    [Fact]
    public void Merge_NewsConfirmsDoubtfulPlayer()
    {
        var doubtful = new TeamAbsence("Beşiktaş", "L. Trossard", TeamAbsence.Doubtful, MatchForecast.Models.Common.LocalizedText.Of("Belirsiz", null), 1);
        var injured = doubtful with { Status = TeamAbsence.Injured };

        Assert.Equal(TeamAbsence.Doubtful, Assert.Single(ApiFootballInjuries.Merge([doubtful], [injured])).Status);
        Assert.Equal(TeamAbsence.Injured, Assert.Single(ApiFootballInjuries.Merge([doubtful], [injured], confirms: true)).Status);
        Assert.Equal(TeamAbsence.Injured, Assert.Single(ApiFootballInjuries.Merge([injured], [doubtful], confirms: true)).Status);
    }

    /// <summary>
    /// Maç önü haberindeki eksik ve kaynağı, önbellekteki rapora da eklenir; Türkiye dışındaki maçta haber okunmaz.
    /// </summary>
    [Fact]
    public async Task MatchNews_CompletesTheReport_ForTurkishMatches()
    {
        var match = Match(TodayNoon.AddHours(8)) with { Country = "Turkey", HomeTeamId = 1, AwayTeamId = 2 };
        _squads.Setup(s => s.GetSquadAsync(2, It.IsAny<CancellationToken>())).ReturnsAsync([new SquadPlayer(501, "L. Trossard", "Attacker", 11, null)]);
        var article = new ScoreArticle("l", "https://haber.example/1", "Haber", $"{TodayNoon:yyyy-MM-dd}", "cska sofia trabzonspor", "Sakatlığı süren Trossard forma giyemeyecek.");
        var cache = new InMemoryRedisCacheService();
        await cache.SetAsync(CacheKeys.AbsenceNews(match.Id), new List<ScoreArticle> { article });
        var news = new AbsenceNews(_published.Object, cache, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), NullLogger<AbsenceNews>.Instance);
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse), news: news);

        await researcher.GetAsync(match, CancellationToken.None);
        var cached = await researcher.GetAsync(match, CancellationToken.None);
        var foreign = await researcher.GetAsync(match with { Id = 7, Country = "World" }, CancellationToken.None);

        Assert.Equal(TeamAbsence.Injured, Assert.Single(cached.Players, p => p.PlayerId == 501).Status);
        Assert.Single(cached.Sources, s => s.Url == article.Url);
        Assert.Contains("L. Trossard: Injured", bodies[0]);
        Assert.DoesNotContain(foreign.Players, p => p.PlayerId == 501);
    }

    [Fact]
    public async Task ReturnsPending_AndDoesNotSearch_BeyondPreliminaryWindow()
    {
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse), preliminaryDaysAhead: 1);

        var report = await researcher.GetAsync(Match(DateTimeOffset.Now.AddDays(2)), CancellationToken.None);

        Assert.Equal(AbsenceReport.Pending, report.State);
        Assert.Empty(bodies);
    }

    [Fact]
    public async Task DayBeforeMatch_SearchesOnce_AsPreliminary()
    {
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse));
        var match = Match(DateTime.Now.Date.AddDays(1).AddHours(20)); // Yarın 20:00

        var report = await researcher.GetAsync(match, CancellationToken.None);
        await researcher.GetAsync(match, CancellationToken.None); // Önbellekten

        Assert.Equal(AbsenceReport.Preliminary, report.State);
        Assert.True(report.IsResearched);
        Assert.Equal(3, report.Players.Count);
        var body = Assert.Single(bodies);
        // İstek gövdesi JSON'da Türkçe harfler kaçışlı (\u00E7) yazıldığı için ASCII kısım aranır.
        Assert.Contains("Not: Bug", body);
    }

    [Fact]
    public async Task TwoDaysBeforeMatch_IsAlsoPreliminary_ByDefault()
    {
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse), preliminaryDaysAhead: new AbsencesOptions().PreliminaryDaysAhead);

        var report = await researcher.GetAsync(Match(DateTime.Now.Date.AddDays(2).AddHours(20)), CancellationToken.None);

        Assert.Equal(AbsenceReport.Preliminary, report.State);
        Assert.Contains("Not: Bug", Assert.Single(bodies));
    }

    [Fact]
    public async Task ThreeDaysBeforeMatch_IsPending_ByDefault_WithoutSearch()
    {
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse), preliminaryDaysAhead: new AbsencesOptions().PreliminaryDaysAhead);

        var report = await researcher.GetAsync(Match(DateTime.Now.Date.AddDays(3).AddHours(20)), CancellationToken.None);

        Assert.Equal(AbsenceReport.Pending, report.State);
        Assert.Empty(bodies);
    }

    [Fact]
    public void PreliminaryTtl_IsDailyRefresh_EndingAtMatchDayStart()
    {
        var opt = new AbsencesOptions { PreliminaryCacheHours = 24 };

        Assert.Equal(TimeSpan.FromHours(24), GeminiAbsenceResearcher.PreliminaryTtl(TimeSpan.FromDays(4), opt));
        Assert.Equal(TimeSpan.FromHours(5), GeminiAbsenceResearcher.PreliminaryTtl(TimeSpan.FromHours(5), opt));
        Assert.Equal(TimeSpan.FromMinutes(1), GeminiAbsenceResearcher.PreliminaryTtl(TimeSpan.Zero, opt));
    }

    [Fact]
    public async Task DayBeforeMatch_IsPending_WhenPreliminaryDisabled()
    {
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse), preliminaryDaysAhead: 0);

        var report = await researcher.GetAsync(Match(DateTime.Now.Date.AddDays(1).AddHours(20)), CancellationToken.None);

        Assert.Equal(AbsenceReport.Pending, report.State);
        Assert.Empty(bodies);
    }

    [Fact]
    public async Task OnMatchDay_DoesNotSendPreliminaryNote()
    {
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse));

        var report = await researcher.GetAsync(Match(DateTimeOffset.Now), CancellationToken.None);

        Assert.Equal(AbsenceReport.Ready, report.State);
        Assert.DoesNotContain("Not: Bug", Assert.Single(bodies));
    }

    [Theory]
    [InlineData(false, "test-key")]
    [InlineData(true, "")]
    public async Task ReturnsUnavailable_AndDoesNotSearch_WhenDisabledOrNoKey(bool enabled, string apiKey)
    {
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse), enabled, apiKey);

        var report = await researcher.GetAsync(Match(DateTimeOffset.Now), CancellationToken.None);

        Assert.Equal(AbsenceReport.Unavailable, report.State);
        Assert.Empty(bodies);
    }

    [Fact]
    public async Task OnMatchDay_SearchesWithGoogle_AndParsesPlayersAndSources()
    {
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse));

        var report = await researcher.GetAsync(Match(DateTimeOffset.Now), CancellationToken.None);

        Assert.Contains("\"google_search\"", Assert.Single(bodies));
        Assert.Equal(AbsenceReport.Ready, report.State);
        // Takım adı fikstüre eşlenir, tanınmayan takım ve tekrar eden oyuncu atılır, tanınmayan durum Şüpheli olur.
        Assert.Collection(report.Players,
            p => Assert.Equal(("Trabzonspor", "Okay Yokuşlu", TeamAbsence.Injured, "Knock"), (p.Team, p.Player, p.Status, p.Reason.En)),
            p => Assert.Equal(("Trabzonspor", "Umut Nayir", TeamAbsence.NotInSquad), (p.Team, p.Player, p.Status)),
            p => Assert.Equal(("CSKA Sofia", "X. Player", TeamAbsence.Doubtful), (p.Team, p.Player, p.Status)));
        Assert.Equal(new[] { "trabzonspor.org.tr", "uefa.com" }, report.Sources.Select(s => s.Title));
        Assert.NotNull(report.CheckedAt);
        // Google kaynakları geldiği için model adresleri denetlenmez.
        _links.Verify(x => x.FilterReachableAsync(It.IsAny<IReadOnlyList<AbsenceSource>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RecordsUsage_WithSearchToolTokens_AndUniqueNonEmptyQueries()
    {
        var (researcher, _) = Create(() => Json(HttpStatusCode.OK, GroundedResponse));

        await researcher.GetAsync(Match(DateTimeOffset.Now), CancellationToken.None);

        // Girdi: 400 + 600 (arama sonuçları); çıktı: 150 + 50 (düşünme). Boş ve tekrar eden (büyük/küçük harf) sorgu sayılmaz.
        _usage.Verify(x => x.RecordSearchAsync(1636402, "gemini-test",
            It.Is<AiCompletion>(c => c.InputTokens == 1000 && c.OutputTokens == 200), 2, null,
            It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task WithoutGroundingChunks_UsesModelSources_OnlyIfReachable_AndAssumesOneSearch()
    {
        var (researcher, _) = Create(() => Json(HttpStatusCode.OK, ResponseWithModelSources));

        var report = await researcher.GetAsync(Match(DateTimeOffset.Now), CancellationToken.None);

        Assert.Equal(AbsenceReport.Ready, report.State);
        var source = Assert.Single(report.Sources); // Tekrar eden adres bir kez, açılamayan adres hiç gösterilmez
        Assert.Equal(("Kulüp", "https://club.example/news"), (source.Title, source.Url));
        _usage.Verify(x => x.RecordSearchAsync(1636402, "gemini-test", It.IsNotNull<AiCompletion>(), 1, null,
            It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RecordsFailedSearch_WithStatusCode_AndNoQueries()
    {
        var (researcher, _) = Create(() => Json(HttpStatusCode.TooManyRequests, """{"error":{"message":"quota"}}"""));

        await researcher.GetAsync(Match(DateTimeOffset.Now), CancellationToken.None);

        _usage.Verify(x => x.RecordSearchAsync(1636402, "gemini-test", null, 0, 429,
            It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SkipsSearch_WhenMonthlySearchLimitIsReached()
    {
        _usage.Setup(x => x.SearchQueriesThisMonthAsync(It.IsAny<CancellationToken>())).ReturnsAsync(5000); // Varsayılan sınır 5000
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse));

        var report = await researcher.GetAsync(Match(DateTimeOffset.Now), CancellationToken.None);

        Assert.Equal(AbsenceReport.Unavailable, report.State);
        Assert.Empty(bodies); // Gemini'ye istek gitmedi
        _usage.Verify(x => x.RecordSearchAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<AiCompletion?>(), It.IsAny<int>(),
            It.IsAny<int?>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DoesNotRecordUsage_WhenServedFromCache_OrBeforeMatchDay()
    {
        // Ön bilgi kapalı: maç gününden önce arama (ve kullanım kaydı) yok.
        var (researcher, _) = Create(() => Json(HttpStatusCode.OK, GroundedResponse), preliminaryDaysAhead: 0);
        var match = Match(DateTimeOffset.Now);

        await researcher.GetAsync(match, CancellationToken.None);
        await researcher.GetAsync(match, CancellationToken.None);
        await researcher.GetAsync(Match(DateTimeOffset.Now.AddDays(2)), CancellationToken.None);

        _usage.Verify(x => x.RecordSearchAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<AiCompletion?>(), It.IsAny<int>(),
            It.IsAny<int?>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CachesResult_SoSearchRunsOncePerFixture()
    {
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse));
        var match = Match(DateTimeOffset.Now);

        await researcher.GetAsync(match, CancellationToken.None);
        await researcher.GetAsync(match, CancellationToken.None);

        Assert.Single(bodies);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"message":"Search grounding is not supported on the free tier"}}""")]
    [InlineData(HttpStatusCode.OK, """{"candidates":[{"content":{"parts":[{"text":"Bilgi bulamadım."}]}}]}""")]
    public async Task ReturnsUnavailable_OnErrorOrInvalidAnswer(HttpStatusCode code, string body)
    {
        var (researcher, _) = Create(() => Json(code, body));

        var report = await researcher.GetAsync(Match(DateTimeOffset.Now), CancellationToken.None);

        Assert.Equal(AbsenceReport.Unavailable, report.State);
    }

    private sealed class StubHandler(Func<HttpResponseMessage> responder, List<string> bodies) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));

            return responder();
        }
    }

    // ---------- VAR: ikinci arama yok ----------

    private const string RefereeWithoutVarResponse = """
        { "candidates": [{ "content": { "parts": [ { "text": "{\"players\":[],\"referee\":{\"name\":\"Cihan Aydın\",\"yellowPerMatch\":4.4,\"var\":null,\"avar\":null}}" } ] } }] }
        """;

    [Fact]
    public async Task MatchDay_RefereeWithoutVar_DoesNotRunSecondSearch()
    {
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, RefereeWithoutVarResponse));

        var report = await researcher.GetAsync(Match(TodayNoon.AddHours(2)), CancellationToken.None);

        Assert.Single(bodies);
        Assert.Equal("Cihan Aydın", report.Referee!.Name);
        Assert.Null(report.Referee.Var);
    }

    // ---------- Hakem ----------

    private static JsonElement Referee(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void ParseReferee_ReadsStats_ComputesStrictness_AndDropsImplausibleNumbers()
    {
        var r = GeminiAbsenceResearcher.ParseReferee(Referee("""
            { "name": "Halil Umut Meler", "matches": "12", "yellowPerMatch": 5.3, "redPerMatch": 0.2,
              "penaltiesPerMatch": 0.3, "foulsPerMatch": 140, "style": "Kartı erken çıkarır.", "styleEn": "Books early." }
            """), officialName: null);

        Assert.NotNull(r);
        Assert.Equal(("Halil Umut Meler", 12, 5.3, 0.2, 0.3), (r!.Name, r.Matches, r.YellowPerMatch, r.RedPerMatch, r.PenaltiesPerMatch));
        Assert.Null(r.FoulsPerMatch); // Maç başı 140 faul makul değil
        Assert.Equal(RefereeInfo.Strict, r.Strictness);
        Assert.Equal("Books early.", r.Style!.En);
    }

    [Fact]
    public void ParseReferee_KeepsOfficialName_AndDropsStats_WhenModelFoundAnotherPerson()
    {
        var same = GeminiAbsenceResearcher.ParseReferee(Referee("""{ "name": "H. U. Meler", "yellowPerMatch": 4.0 }"""), "Halil Umut Meler");
        var other = GeminiAbsenceResearcher.ParseReferee(Referee("""{ "name": "Cüneyt Çakır", "yellowPerMatch": 4.0 }"""), "Halil Umut Meler");

        Assert.Equal(("Halil Umut Meler", 4.0, RefereeInfo.Balanced), (same!.Name, same.YellowPerMatch, same.Strictness));
        Assert.Equal("Halil Umut Meler", other!.Name);
        Assert.Null(other.YellowPerMatch);
    }

    // Hakemin ülkesi web aramasından: tanınan ülke adı bayrak koduna çevrilir, tanınmayan / boş null.
    [Theory]
    [InlineData("Turkey", "tr")]
    [InlineData("Netherlands", "nl")]
    [InlineData("Atlantis", null)]
    [InlineData(null, null)]
    public void ParseReferee_MapsCountryToFlagCode(string? country, string? expected)
    {
        var json = country is null ? """{ "name": "Ozan Ergün" }""" : $$"""{ "name": "Ozan Ergün", "country": "{{country}}" }""";
        Assert.Equal(expected, GeminiAbsenceResearcher.ParseReferee(Referee(json), "Ozan Ergun")!.Country);
    }

    [Fact]
    public void ParseReferee_ReadsVarOfficials_AndDropsInvalidOnes()
    {
        var r = GeminiAbsenceResearcher.ParseReferee(Referee("""
            { "name": "Halil Umut Meler", "yellowPerMatch": 4.8, "var": "Ali Şansalan", "avar": "Mehmet Türkmen" }
            """), "Halil Umut Meler")!;
        Assert.Equal(("Ali Şansalan", "Mehmet Türkmen"), (r.Var, r.Avar));

        // Orta hakemle aynı kişi, rakam içeren ad ve VAR ile aynı AVAR atılır.
        var bad = GeminiAbsenceResearcher.ParseReferee(Referee("""
            { "name": "Halil Umut Meler", "var": "H. U. Meler", "avar": "Hakem 2" }
            """), "Halil Umut Meler")!;
        Assert.Null(bad.Var);
        Assert.Null(bad.Avar);
        var same = GeminiAbsenceResearcher.ParseReferee(Referee("""{ "name": "Halil Umut Meler", "var": "Ali Şansalan", "avar": "A. Şansalan" }"""), null)!;
        Assert.Equal(("Ali Şansalan", (string?)null), (same.Var, same.Avar));
    }

    [Fact]
    public void ParseReferee_DropsVar_WhenModelFoundAnotherReferee()
    {
        var r = GeminiAbsenceResearcher.ParseReferee(Referee("""{ "name": "Cüneyt Çakır", "var": "Ali Şansalan" }"""), "Halil Umut Meler")!;

        Assert.Equal("Halil Umut Meler", r.Name);
        Assert.Null(r.Var);
    }

    [Fact]
    public void ParseReferee_ReturnsNull_WhenNothingFound()
    {
        Assert.Null(GeminiAbsenceResearcher.ParseReferee(null, null));
        Assert.Null(GeminiAbsenceResearcher.ParseReferee(Referee("null"), null));
        // API-Football adı biliyorsa model bulamasa da ad gösterilir (istatistiksiz).
        var nameOnly = GeminiAbsenceResearcher.ParseReferee(Referee("null"), "Halil Umut Meler");
        Assert.Equal(("Halil Umut Meler", (double?)null), (nameOnly!.Name, nameOnly.YellowPerMatch));
    }

    [Fact]
    public async Task SendsOfficialRefereeName_InUserPrompt()
    {
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse));

        await researcher.GetAsync(Match(DateTimeOffset.Now) with { Referee = "Halil Umut Meler" }, CancellationToken.None);

        // VAR bulunamasa da ikinci arama yapılmaz; tek istek resmi hakemi taşır.
        Assert.Single(bodies);
        Assert.Contains("Hakem (resmi atama): Halil Umut Meler", bodies[0]);
    }

    [Fact]
    public void ParseForm_MapsTeams_NormalizesLast5_AndIgnoresStandingsFields()
    {
        // Sıra ve iç saha / deplasman ortalamaları API-Football puan durumundan gelir: modelin yazdığı değerler alınmaz.
        var form = GeminiAbsenceResearcher.ParseForm(Referee("""
            [ { "team": "Trabzonspor A.Ş.", "last5": "G, G, B, M, G", "leaguePosition": 3, "venueMatches": "7",
                "venueGoalsFor": 1.4, "venueGoalsAgainst": 1.1, "xgFor": 1.3 },
              { "team": "CSKA Sofia", "last5": "WWDLW" },
              { "team": "Başka Takım", "last5": "WWWWW" } ]
            """), Match(DateTimeOffset.Now));

        // Ev sahibi önce; tanınmayan takım atılır.
        Assert.Equal(new[] { "CSKA Sofia", "Trabzonspor" }, form.Select(f => f.Team));
        var away = form[1];
        Assert.Equal("WWDLW", away.Last5);
        Assert.Equal((null, null, null, null), (away.LeaguePosition, away.VenueMatches, away.VenueGoalsFor, away.VenueGoalsAgainst));
    }

    [Fact]
    public void ParseForm_SkipsTeamsWithoutData_AndInvalidLast5()
    {
        var form = GeminiAbsenceResearcher.ParseForm(Referee("""
            [ { "team": "Trabzonspor", "last5": "WWXLW", "leaguePosition": 0 },
              { "team": "CSKA Sofia", "last5": "WWDLWDL" } ]
            """), Match(DateTimeOffset.Now));

        Assert.Empty(form);
        Assert.Empty(GeminiAbsenceResearcher.ParseForm(null, Match(DateTimeOffset.Now)));
        Assert.Empty(GeminiAbsenceResearcher.ParseForm(Referee("null"), Match(DateTimeOffset.Now)));
    }

    [Fact]
    public void ParseForm_KeepsLastMatchDate_OnlyIfBeforeMatchAndWithin30Days()
    {
        var match = Match(DateTimeOffset.Now);
        var day = DateOnly.FromDateTime(match.Kickoff.ToLocalTime().DateTime);
        string D(int offset) => day.AddDays(offset).ToString("yyyy-MM-dd");
        var form = GeminiAbsenceResearcher.ParseForm(Referee($$"""
            [ { "team": "CSKA Sofia", "lastMatchDate": "{{D(-3)}}", "lastMatchCompetition": "Bulgarian Cup" },
              { "team": "Trabzonspor", "last5": "WDW", "lastMatchDate": "{{D(0)}}", "lastMatchCompetition": "Süper Lig" } ]
            """), match);

        // Yalnızca tarihi olan takım da listede kalır (dinlenme için).
        Assert.Equal((day.AddDays(-3), "Bulgarian Cup"), (form[0].LastMatchDate, form[0].LastMatchCompetition));
        // Maç günüyle aynı tarih geçersiz: tarih ve turnuva atılır, form verisi kalır.
        Assert.Equal(("WDW", (DateOnly?)null, (string?)null), (form[1].Last5, form[1].LastMatchDate, form[1].LastMatchCompetition));

        var old = GeminiAbsenceResearcher.ParseForm(Referee($$"""[ { "team": "CSKA Sofia", "lastMatchDate": "{{D(-31)}}" }, { "team": "Trabzonspor", "lastMatchDate": "26.11.2026" } ]"""), match);
        Assert.Empty(old); // 30 günden eski ve biçimi yanlış tarih => takımın başka verisi yok
    }

    [Fact]
    public async Task OnMatchDay_ReadsForm_FromSameSearch()
    {
        const string body = """
            { "candidates": [{ "content": { "parts": [ { "text": "{\"players\":[],\"form\":[{\"team\":\"Trabzonspor\",\"last5\":\"WDW\",\"leaguePosition\":4}]}" } ] } }] }
            """;
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, body));

        var report = await researcher.GetAsync(Match(DateTimeOffset.Now), CancellationToken.None);

        Assert.Single(bodies); // Ek arama yok
        var f = Assert.Single(report.Form!);
        // Sıra API-Football puan durumundan gelir (StandingsForm): modelin yazdığı leaguePosition alınmaz.
        Assert.Equal(("Trabzonspor", "WDW", (int?)null), (f.Team, f.Last5, f.LeaguePosition));
    }

    // ---- Kadro: mevki ve fotoğraf ----

    private static readonly SquadPlayer Okay = new(501, "O. Yokuşlu", SquadPlayer.Midfielder, 5, "https://media.api-sports.io/football/players/501.png");
    private static readonly SquadPlayer Nayir = new(502, "U. Nayir", SquadPlayer.Attacker, 9, "https://media.api-sports.io/football/players/502.png");
    private static readonly SquadPlayer OtherYokuslu = new(503, "A. Yokuşlu", SquadPlayer.Defender, 4, null);

    [Fact]
    public async Task WithTeamIds_AddsSquadToPrompt_AndEnrichesPlayers_ById_ThenByName()
    {
        _squads.Setup(x => x.GetSquadAsync(611, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<SquadPlayer>)[Okay, Nayir, OtherYokuslu]);
        _squads.Setup(x => x.GetSquadAsync(700, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("quota")); // Kadro alınamayan takım: yalnızca adla
        const string body = """
            { "candidates": [{ "content": { "parts": [ { "text": "{\"players\":[{\"team\":\"Trabzonspor\",\"player\":\"Okay Yokuşlu\",\"playerId\":501,\"status\":\"Injured\"},{\"team\":\"Trabzonspor\",\"player\":\"Umut Nayir\",\"playerId\":999,\"status\":\"Suspended\"},{\"team\":\"CSKA Sofia\",\"player\":\"X. Player\",\"status\":\"Injured\"}]}" } ] } }] }
            """;
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, body));
        var match = Match(DateTimeOffset.Now) with { HomeTeamId = 700, AwayTeamId = 611 };

        var report = await researcher.GetAsync(match, CancellationToken.None);

        Assert.Contains("501: O. Yoku", Assert.Single(bodies));
        Assert.Collection(report.Players,
            p => Assert.Equal((501, SquadPlayer.Midfielder, 5, Okay.Photo), (p.PlayerId, p.Position, p.Number, p.Photo)),
            // Kadroda olmayan id (999) yok sayılır, isimle eşlenir.
            p => Assert.Equal((502, SquadPlayer.Attacker), (p.PlayerId, p.Position)),
            p => Assert.Equal(((int?)null, (string?)null), (p.PlayerId, p.Photo)));
    }

    [Fact]
    public async Task WithoutTeamIds_DoesNotLoadSquads()
    {
        var (researcher, bodies) = Create(() => Json(HttpStatusCode.OK, GroundedResponse));

        var report = await researcher.GetAsync(Match(DateTimeOffset.Now), CancellationToken.None);

        Assert.DoesNotContain("Kadrolar", Assert.Single(bodies));
        Assert.All(report.Players, p => Assert.Null(p.PlayerId));
        _squads.Verify(x => x.GetSquadAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("Okay Yokuşlu", 501)]   // Soyadı iki adayda var, baş harf ayırır
    [InlineData("okay yokuslu", 501)]   // Aksan ve büyük/küçük harf yok sayılır
    [InlineData("U. Nayir", 502)]       // Tam ad eşit
    [InlineData("Nayir", 502)]          // Yalnızca soyadı
    [InlineData("Emre Yokuşlu", null)]  // Baş harf hiçbir adaya uymuyor: eşleştirme yok
    [InlineData("Mauro Icardi", null)]  // Kadroda yok
    public void SquadMatcher_MatchesByName_OnlyWhenUnique(string player, int? expected)
    {
        Assert.Equal(expected, SquadMatcher.Find(player, null, [Okay, Nayir, OtherYokuslu])?.Id);
    }

    [Fact]
    public void ParseSquad_ReadsPlayers_AndKeepsOnlyHttpsPhotos()
    {
        using var doc = JsonDocument.Parse("""
            { "response": [ { "team": { "id": 611 }, "players": [
              { "id": 501, "name": "O. Yokuşlu", "number": 5, "position": "Midfielder", "photo": "https://media.api-sports.io/football/players/501.png" },
              { "id": 502, "name": "U. Nayir", "number": null, "position": "Unknown", "photo": "http://insecure.example/502.png" },
              { "id": null, "name": "No Id" } ] } ] }
            """);

        var squad = ApiFootballOddsProvider.ParseSquad(doc.RootElement);

        Assert.Equal(2, squad.Count);
        Assert.Equal((5, SquadPlayer.Midfielder), (squad[0].Number, squad[0].Position));
        Assert.Equal(((int?)null, (string?)null, (string?)null), (squad[1].Number, squad[1].Position, squad[1].Photo));
    }

    // Yayıncı: kısa kanal adı kabul edilir; "bilinmiyor" / boş / uzun açıklama atılır.
    [Theory]
    [InlineData("beIN SPORTS 1", "beIN SPORTS 1")]
    [InlineData("  TRT Spor ", "TRT Spor")]
    [InlineData("beIN Sports", "beIN SPORTS")]
    [InlineData("TRT Spor ve Bein Sports Max 1", "TRT Spor, beIN SPORTS MAX 1")]
    [InlineData("TRT Spor ve beIN SPORTS", "TRT Spor, beIN SPORTS")]
    [InlineData("null", null)]
    [InlineData("Bilinmiyor", null)]
    [InlineData("", null)]
    [InlineData("Bu maçın yayıncısı henüz açıklanmadı ancak beIN Sports olması bekleniyor", null)]
    public void Broadcaster_KeepsOnlyShortChannelNames(string? raw, string? expected) =>
        Assert.Equal(expected, GeminiAbsenceResearcher.Broadcaster(raw));

    // Model broadcast'ı dizi ya da nesne olarak yazsa da ilk metin alınır; cevabın geri kalanı bozulmaz.
    [Theory]
    [InlineData("\"beIN SPORTS 1\"", "beIN SPORTS 1")]
    [InlineData("[\"beIN SPORTS 1\", \"beIN SPORTS 1 HD\"]", "beIN SPORTS 1")]
    [InlineData("{ \"tr\": \"TRT Spor\" }", "TRT Spor")]
    [InlineData("null", null)]
    [InlineData("42", null)]
    public void Broadcaster_AcceptsStringArrayOrObject(string json, string? expected)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(expected, GeminiAbsenceResearcher.Broadcaster((JsonElement?)doc.RootElement));
    }

    // Kanal adı tek biçimde: kelime başları büyük, kısaltmalar korunur.
    [Theory]
    [InlineData("tabii spor", "Tabii Spor")]
    [InlineData("TABII SPOR 1", "Tabii Spor 1")]
    [InlineData("beIN SPORTS 1", "beIN SPORTS 1")]
    [InlineData("bein sports max 2", "beIN SPORTS MAX 2")]
    [InlineData("TRT Spor Ve Bein Sports Max 1", "TRT Spor, beIN SPORTS MAX 1")]
    [InlineData("Exxen / S Sport Plus", "Exxen, S Sport Plus")]
    [InlineData("TV8,5", "TV8,5")]
    [InlineData("TRT Spor, trt spor", "TRT Spor")]
    [InlineData("TNT SPORTS", "TNT Sports")]
    [InlineData("trt spor", "TRT Spor")]
    [InlineData("S Sport Plus", "S Sport Plus")]
    [InlineData("D-SMART", "D-Smart")]
    [InlineData("TIVIBU SPOR", "Tivibu Spor")]
    public void BroadcasterName_UsesTitleCaseAndKeepsAcronyms(string raw, string expected) =>
        Assert.Equal(expected, GeminiAbsenceResearcher.BroadcasterName(raw));

    // Numarasız "beIN SPORTS" tek başına gösterilir (yayıncı boş kalmaz); aynı markanın numaralı kanalı da yazılmışsa atılır.
    [Theory]
    [InlineData("Bein Sports", "beIN SPORTS")]
    [InlineData("TRT Spor Ve Bein Sports", "TRT Spor, beIN SPORTS")]
    [InlineData("Bein Sports, beIN SPORTS 2", "beIN SPORTS 2")]
    [InlineData("Bein Sports 2", "beIN SPORTS 2")]
    [InlineData(null, null)]
    public void Precise_DropsBareBrand_OnlyNextToANumberedChannel(string? raw, string? expected) =>
        Assert.Equal(expected, GeminiAbsenceResearcher.Precise(raw));
}
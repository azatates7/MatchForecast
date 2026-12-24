using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Ask;
using MatchForecast.Api.Services.Fixtures;
using MatchForecast.Api.Services.Security;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Seed;
using MatchForecast.Infrastructure.AI;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace MatchForecast.Tests;

// "Bana Sor": önce önbellek, yoksa veritabanı, o da yoksa takımların geçmiş maçları; kayıt yoksa AI çağrılmaz.
public sealed class AskTests : IClassFixture<WebApplicationFactory<Program>>, IDisposable
{
    private const int TodayId = 501;
    private readonly WebApplicationFactory<Program> _factory;
    private readonly Mock<IForecastAiClient> _ai = new();
    private readonly List<string> _prompts = [];
    private readonly string _calendarPath = Path.Combine(Path.GetTempPath(), $"mf-fixtures-{Guid.NewGuid():N}.json");

    // Gün sınırında kaymasın diye bugünün İstanbul gününün son dakikası.
    private static DateTimeOffset Kickoff =>
        IstanbulTime.FromLocal(IstanbulTime.Today.ToDateTime(new TimeOnly(23, 59)));

    private static readonly MatchSummary Today =
        new(TodayId, Kickoff, "Süper Lig", "Turkey", "Trabzonspor", "Başakşehir", "NS");

    public AskTests(WebApplicationFactory<Program> factory)
    {
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetMatchesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        odds.Setup(o => o.GetMatchesAsync(IstanbulTime.Today, It.IsAny<CancellationToken>()))
            .ReturnsAsync([Today, Today with { Id = 502, League = "Premier League", Country = "England", HomeTeam = "Arsenal", AwayTeam = "Chelsea" }]);
        odds.Setup(o => o.GetMatchAsync(TodayId, It.IsAny<CancellationToken>())).ReturnsAsync(Today);
        odds.Setup(o => o.GetLineupsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _ai.Setup(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), "minimal", It.IsAny<CancellationToken>()))
            .Callback<string, string, string?, CancellationToken>((_, prompt, _, _) => _prompts.Add(prompt))
            .ReturnsAsync(new AiCompletion("""{"answer":"Trabzonspor önde."}"""));

        _factory = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.AddSingleton(odds.Object);
            services.AddSingleton(_ai.Object);
            // Geliştiricinin kendi fikstür dosyası testlere karışmasın.
            services.Configure<FixtureCalendarOptions>(o => o.Path = _calendarPath);
        })).WithTestJwt();
    }

    private static ForecastResult Forecast(MatchSummary match, int home) =>
        new(match, new("Özet", "Summary"), new OutcomeProbabilities(home, 25, 75 - home, 50, null, null, null), [], [], DateTimeOffset.Now);

    private async Task CacheAsync(ForecastResult forecast) =>
        await _factory.Services.GetRequiredService<IRedisCacheService>().SetAsync(CacheKeys.Forecast(forecast.Match.Id), forecast);

    private async Task SaveAsync(ForecastResult forecast, MatchResult? result = null)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Forecasts.Add(new ForecastRecord
        {
            FixtureId = forecast.Match.Id,
            Kickoff = TimeZoneInfo.ConvertTime(forecast.Match.Kickoff, IstanbulTime.Zone).DateTime,
            Country = forecast.Match.Country,
            League = forecast.Match.League,
            HomeTeam = forecast.Match.HomeTeam,
            AwayTeam = forecast.Match.AwayTeam,
            ResultJson = JsonSerializer.Serialize(forecast, JsonSerializerOptions.Web)
        });
        if (result is not null)
            db.MatchResults.Add(result);

        await db.SaveChangesAsync();
    }

    // CreateAuthorizedClient yeni bir sunucu (boş veritabanı) açardı; kayıtların yazıldığı sunucu kullanılmalı.
    private HttpClient Client(string role)
    {
        var client = _factory.CreateClient();
        var token = _factory.Services.GetRequiredService<JwtTokenService>().CreateAccessToken(1, "test", [role]);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);

        return client;
    }

    private async Task<AskResponse> AskAsync(string question, int? fixtureId = null, string role = RoleNames.Admin, string? team = null)
    {
        var response = await Client(role).PostAsJsonAsync("/api/ask", new AskRequest(question, fixtureId, team));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<AskResponse>())!;
    }

    [Fact]
    public async Task Ask_ThisMatch_UsesCachedForecast_BeforeDatabase()
    {
        await CacheAsync(Forecast(Today, 61));
        await SaveAsync(Forecast(Today, 40));

        var answer = await AskAsync("Bu maç ne olur ?", TodayId);

        Assert.Equal("Trabzonspor önde.", answer.Answer);
        Assert.Equal(new AskSource(AskSource.Cache, TodayId, "Trabzonspor – Başakşehir"), Assert.Single(answer.Sources));
        Assert.Contains("Trabzonspor %61", Assert.Single(_prompts));
    }

    [Fact]
    public async Task Ask_ByTeamName_FallsBackToDatabase_AndSameQuestionIsNotAskedTwice()
    {
        await SaveAsync(Forecast(Today, 40));

        var first = await AskAsync("Trabzon'un maçı nasıl biter ?");
        var second = await AskAsync("Trabzon'un maçı nasıl biter ?");

        Assert.Equal(AskSource.Database, Assert.Single(first.Sources).Kind);
        Assert.Equal(first.Answer, second.Answer);
        Assert.Single(_prompts); // İkinci cevap önbellekten
    }

    [Fact]
    public async Task Ask_WithoutForecast_AddsPastMatchesOnlyWhenAsked()
    {
        var past = Today with { Id = 400, Kickoff = Kickoff.AddDays(-9), AwayTeam = "Göztepe", Status = "NS" };
        await SaveAsync(Forecast(past, 55), new MatchResult { FixtureId = 400, Status = "FT", HomeGoals = 2, AwayGoals = 1 });

        var answer = await AskAsync("Trabzonspor Başakşehir maçı ne olur ?");

        Assert.Equal(AskSource.Fixture, Assert.Single(answer.Sources).Kind);
        Assert.Contains("Tahmini yok", _prompts[0]);
        Assert.DoesNotContain("sonuç 2-1", _prompts[0]);

        answer = await AskAsync("Trabzonspor'un son maçları nasıl bitti ?");

        Assert.Equal([AskSource.Fixture, AskSource.Similar], answer.Sources.Select(s => s.Kind));
        Assert.Contains("sonuç 2-1", _prompts[1]);
    }

    [Fact]
    public async Task Ask_TeamWithoutUpcomingMatch_UsesNearestSavedMatches()
    {
        await SaveAsync(Forecast(Today with { Id = 401, Kickoff = Kickoff.AddDays(-20), HomeTeam = "Göztepe", AwayTeam = "Rizespor" }, 55));

        var answer = await AskAsync("Göztepe ne yapar ?", TodayId);

        Assert.Equal((AskSource.Similar, 401), (Assert.Single(answer.Sources).Kind, answer.Sources[0].FixtureId));
    }

    public void Dispose() => File.Delete(_calendarPath);

    private void SaveCalendar(params MatchSummary[] matches) =>
        _factory.Services.GetRequiredService<FixtureCalendarStore>().Write(
            new FixtureCalendar(DateTimeOffset.UtcNow, IstanbulTime.Today.AddDays(2), IstanbulTime.Today.AddDays(37), [], matches));

    // Yakın günlerde maçı olmayan takım: geçmiş maçı değil, fikstür dosyasındaki en yakın maçı söylenir.
    [Fact]
    public async Task Ask_TeamPlayingLater_UsesFixtureCalendar()
    {
        await SaveAsync(Forecast(Today with { Id = 401, Kickoff = Kickoff.AddDays(-20), HomeTeam = "Göztepe", AwayTeam = "Rizespor" }, 55));
        SaveCalendar(
            Today with { Id = 601, Kickoff = Kickoff.AddDays(5), HomeTeam = "Samsunspor", AwayTeam = "Göztepe", Status = "TBD" },
            Today with { Id = 602, Kickoff = Kickoff.AddDays(12), HomeTeam = "Göztepe", AwayTeam = "Rizespor" });

        var answer = await AskAsync("Göztepe maçı ne olur ?");

        Assert.Equal(new AskSource(AskSource.Fixture, 601, "Samsunspor – Göztepe"), Assert.Single(answer.Sources));
        Assert.Contains("(saati henüz açıklanmadı).", _prompts[0]);
        Assert.Contains("Tahmini yok", _prompts[0]);

        answer = await AskAsync("Göztepe fikstürü nasıl ?");
        Assert.Equal([601, 602], answer.Sources.Select(s => s.FixtureId));

        // Geçmiş sorusu geçmişten cevaplanır.
        answer = await AskAsync("Göztepe'nin geçen maçı nasıl bitti ?");
        Assert.Equal(401, Assert.Single(answer.Sources).FixtureId);
    }

    [Fact]
    public async Task Ask_TodaysMatchComesFirst_AndPostponedCalendarEntryIsIgnored()
    {
        SaveCalendar(
            Today with { Id = 603, Kickoff = Kickoff.AddDays(1), HomeTeam = "Göztepe", AwayTeam = "Rizespor" },
            Today with { Id = 604, Kickoff = Kickoff.AddDays(8), HomeTeam = "Fenerbahçe", AwayTeam = "Trabzonspor" });

        Assert.Equal(TodayId, Assert.Single((await AskAsync("Trabzonspor maçı ne olur ?")).Sources).FixtureId);
        Assert.Equal(TodayId, Assert.Single((await AskAsync("Trabzonspor'un sonraki maçı ne zaman ?")).Sources).FixtureId);
        Assert.Equal(604, Assert.Single((await AskAsync("Fenerbahçe Trabzonspor maçı ne olur ?")).Sources).FixtureId);

        // Yarına yazılmış ama güncel listede olmayan maç ertelenmiştir.
        Assert.DoesNotContain((await AskAsync("Göztepe maçı ne zaman ?")).Sources, s => s.FixtureId == 603);
    }

    [Fact]
    public async Task Ask_WithoutAnyRecord_DoesNotCallAi()
    {
        var answer = await AskAsync("Hava nasıl ?");

        Assert.Empty(answer.Sources);
        Assert.Empty(_prompts);
    }

    // Misafir yalnızca bugünün Süper Lig maçlarını sorabilir; diğer maçın tahmini prompt'a girmez.
    [Fact]
    public async Task Ask_Guest_CannotReachOtherLeagues()
    {
        await CacheAsync(Forecast(Today with { Id = 502, League = "Premier League", Country = "England", HomeTeam = "Arsenal", AwayTeam = "Chelsea" }, 70));

        var answer = await AskAsync("Arsenal maçı ne olur ?", role: RoleNames.Guest);

        Assert.Empty(answer.Sources);
        Assert.Empty(_prompts);
    }

    // Selam, hâl hatır ve teşekkür: açık maç olsa da hazır cevap; AI çağrılmaz.
    [Theory]
    [InlineData("Merhaba", "Merhaba, nasıl yardımcı olabilirim ?")]
    [InlineData("selam ", "Merhaba, nasıl yardımcı olabilirim ?")]
    [InlineData("Nasılsın", "İyiyim, sen nasılsın ?")]
    [InlineData("Teşekkürler", "Rica ederim, başka sorun varsa alabilirim.")]
    public async Task Ask_SmallTalk_AnswersWithoutAi(string message, string expected)
    {
        await CacheAsync(Forecast(Today, 61));

        var answer = await AskAsync(message, TodayId);

        Assert.Equal(expected, answer.Answer);
        Assert.Empty(answer.Sources);
        Assert.Empty(_prompts);
    }

    [Theory]
    [InlineData("SELAMMM!", "Merhaba,")]
    [InlineData("Merhaba, nasılsın ?", "İyiyim,")]
    [InlineData("İyiyim, teşekkürler", "Sevindim,")]
    [InlineData("çok teşekkür ederim", "Rica ederim,")]
    [InlineData("Tamam, sağ ol", "Rica ederim,")]
    [InlineData("thanks", "Rica ederim,")]
    [InlineData("Merhaba, Trabzonspor maçı ne olur ?", null)]
    [InlineData("Trabzonspor nasıl ?", null)]
    [InlineData("how ?", null)]
    [InlineData("tamam", null)]
    [InlineData("?!", null)]
    public void SmallTalk_RepliesOnlyWhenNothingElseIsAsked(string message, string? start)
    {
        var reply = SmallTalk.Reply(message);

        if (start is null)
            Assert.Null(reply);
        else
            Assert.StartsWith(start, reply);
    }

    // Sohbette açık maçın takımı seçildi: soru o takım için; başka takım yazılırsa seçim yok sayılır.
    [Fact]
    public async Task Ask_SelectedTeam_FocusesTheOpenMatch()
    {
        await CacheAsync(Forecast(Today, 61));
        await SaveAsync(Forecast(Today with { Id = 402, Kickoff = Kickoff.AddDays(-9), HomeTeam = "Göztepe", AwayTeam = "Trabzonspor" }, 55));
        await SaveAsync(Forecast(Today with { Id = 403, Kickoff = Kickoff.AddDays(-9), HomeTeam = "Rizespor", AwayTeam = "Başakşehir" }, 55));

        var answer = await AskAsync("Kimler eksik ?", TodayId, team: "away");
        Assert.Equal(TodayId, Assert.Single(answer.Sources).FixtureId);
        Assert.Contains("SORULAN TAKIM: Başakşehir", _prompts[0]);

        answer = await AskAsync("Son maçlarda nasıl ?", TodayId, team: "home");
        Assert.Equal([TodayId, 402], answer.Sources.Select(s => s.FixtureId));

        answer = await AskAsync("Arsenal maçı ne olur ?", TodayId, team: "home");
        Assert.Equal(502, Assert.Single(answer.Sources).FixtureId);
        Assert.DoesNotContain("SORULAN TAKIM", _prompts[^1]);

        SaveCalendar(Today with { Id = 605, Kickoff = Kickoff.AddDays(8), HomeTeam = "Fenerbahçe", AwayTeam = "Başakşehir" });
        answer = await AskAsync("Fikstürü nasıl ?", TodayId, team: "away");
        Assert.Equal([TodayId, 605], answer.Sources.Select(s => s.FixtureId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    public async Task Ask_TooShortQuestion_Returns400(string question)
    {
        var response = await Client(RoleNames.Admin).PostAsJsonAsync("/api/ask", new { question });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("Trabzonspor'un maçı", 1)]
    [InlineData("trabzon basaksehir", 2.1)]
    [InlineData("TRABZONSPOR BAŞAKŞEHİR ne olur", 2)]
    [InlineData("Kim kazanır ?", 0)]
    public void Score_CountsMentionedTeams(string question, double expected) =>
        Assert.Equal(expected, TeamMentions.Score(TeamMentions.Tokens(question), "Trabzonspor", "Başakşehir"));

    // Altyapı, ikinci takım ve kadın takımı yalnızca soruda yazılırsa.
    [Theory]
    [InlineData("Fenerbahçe nin bir sonraki maçı ne zaman", "Fenerbahce U19", 0)]
    [InlineData("Fenerbahçe U19 maçı ne zaman ?", "Fenerbahce U19", 1.25)]
    [InlineData("Fenerbahçe U-19 maçı", "Fenerbahce U19", 1.25)]
    [InlineData("Fenerbahçe 19 yaş altı maçı", "Fenerbahce U19", 1.25)]
    [InlineData("Fenerbahçe U19 maçı", "Fenerbahce U21", 0)]
    [InlineData("Arsenal maçı", "Arsenal W", 0)]
    [InlineData("Arsenal kadın takımı", "Arsenal W", 1.25)]
    [InlineData("Barcelona maçı", "Barcelona B", 0)]
    [InlineData("Fenerbahçe maçı", "Fenerbahçe", 1)]
    public void Score_SkipsOtherSquads_UnlessAsked(string question, string team, double expected) =>
        Assert.Equal(expected, TeamMentions.Score(TeamMentions.Tokens(question), team, "Göztepe U19"));

    // U19 takımının maçı daha yakın olsa da A takımının sıradaki maçı söylenir.
    [Fact]
    public async Task Ask_NextMatch_SkipsYouthTeams()
    {
        SaveCalendar(
            Today with { Id = 606, Kickoff = Kickoff.AddDays(3), HomeTeam = "Fenerbahce U19", AwayTeam = "Goztepe U19" },
            Today with { Id = 607, Kickoff = Kickoff.AddDays(6), HomeTeam = "Samsunspor", AwayTeam = "Fenerbahçe" });

        Assert.Equal(607, Assert.Single((await AskAsync("Fenerbahçe nin bir sonraki maçı ne zaman")).Sources).FixtureId);
        Assert.Equal(606, Assert.Single((await AskAsync("Fenerbahçe U19 bir sonraki maçı ne zaman")).Sources).FixtureId);
    }

    [Fact]
    public void Score_PrefersExactClub_AndIgnoresEverydayWords()
    {
        var question = TeamMentions.Tokens("Manchester City maçını kim kazanır ?");

        Assert.True(TeamMentions.Score(question, "Manchester City", "Fulham") > TeamMentions.Score(question, "Manchester United", "Everton"));
        Assert.Equal(0, TeamMentions.Score(question, "Rubin Kazan", "Leicester City"));
    }

    // "Trabzonspor" sorusuna 1461 Trabzon FK karışmaz; yalnızca "Trabzon" yazılırsa Trabzonspor öndedir.
    [Fact]
    public void Score_DoesNotMixTrabzonsporWith1461Trabzon()
    {
        static double Score(string question, string team) => TeamMentions.Score(TeamMentions.Tokens(question), team, "Alanyaspor");

        foreach (var question in new[] { "Trabzonspor un maçı ne zaman", "Trabzonspor'un maçı", "Trabzonsporun maçı" })
        {
            Assert.Equal(1, Score(question, "Trabzonspor"));
            Assert.Equal(0, Score(question, "1461 Trabzon FK"));
        }

        Assert.True(Score("Trabzon maçı", "Trabzonspor") > Score("Trabzon maçı", "1461 Trabzon FK"));
        Assert.True(Score("1461 Trabzon maçı", "1461 Trabzon FK") > Score("1461 Trabzon maçı", "Trabzonspor"));
    }

    [Theory]
    [InlineData(1, "23 Aralık 2026 Çarşamba günü (Yarın) saat 20:30")]
    [InlineData(0, "22 Aralık 2026 Salı günü saat 20:30")]
    [InlineData(2, "24 Aralık 2026 Perşembe günü saat 20:30")]
    public void DateText_MarksTomorrow(int days, string expected)
    {
        // İstanbul'da 22 Aralık 00:30, UTC'de hâlâ 21 Aralık.
        var now = new DateTimeOffset(2026, 12, 21, 21, 30, 0, TimeSpan.Zero);

        Assert.Equal(expected, AskPrompt.DateText(new DateTimeOffset(2026, 12, 22 + days, 17, 30, 0, TimeSpan.Zero), now));
    }

    [Theory]
    [InlineData("Galatasaray – Muş Sport Klübü", "Galatasaray – Muş Spor Kulübü")]
    [InlineData("""{"name":"Mu\u015f Sport Kl\u00fcb\u00fc"}""", """{"name":"Mu\u015F Spor Kul\u00FCb\u00FC"}""")]
    [InlineData("Galatasaray", "Galatasaray")]
    public void TeamNames_FixesWrongSpelling(string text, string expected) => Assert.Equal(expected, TeamNames.Fix(text));

    [Theory]
    [InlineData("""{"answer":" Evet. "}""", "Evet.")]
    [InlineData("```json\n{\"answer\":\"Evet.\"}\n```", "Evet.")]
    [InlineData("Evet.", "Evet.")]
    [InlineData("{\"answer\": \"yarım", null)]
    [InlineData("{\"answer\":\"\"}", null)]
    public void ParseAnswer_AcceptsJsonOrPlainText(string raw, string? expected) => Assert.Equal(expected, AskPrompt.ParseAnswer(raw));
}

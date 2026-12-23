using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;
using Xunit;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Tests;

// Gece maç analizinin kapsamı: tüm Süper Lig maçları + popüler liglerden (ülke + lig adı) ilk N maç.
public class DailyForecastJobTests
{
    private static readonly DateTimeOffset Day = new(2026, 11, 30, 0, 0, 0, TimeSpan.FromHours(3));
    private static readonly DateOnly Today = new(2026, 11, 30);
    private static readonly int[] ExpectedDomesticIds = [6, 2, 3, 1];
    private static readonly int[] ExpectedCarriedOverIds = [1, 2, 4];
    private static readonly int[] ExpectedCappedIds = [1, 2, 3];

    private static MatchSummary Match(int id, string league, string country, double hour = 20, string status = "NS") =>
        new(id, Day.AddHours(hour), league, country, $"Ev {id}", $"Dep {id}", status);

    private static MatchSummary TeamMatch(int id, string league, int homeId, int awayId, double hour = 20) =>
        Match(id, league, "Spain", hour) with { HomeTeamId = homeId, AwayTeamId = awayId };

    // Günlük üst sınır (DailyForecast:MaxMatches): kontenjansız Süper Lig maçları önce kalır, popüler lig maçları lig sırasıyla sonra; sınırı aşan son maç alınmaz.
    [Fact]
    public void SelectTargets_MaxMatches_KeepsSuperLigFirstThenPopularLeagues()
    {
        var all = new[]
        {
            Match(1, "Süper Lig", "Turkey", hour: 19),
            Match(2, "Süper Lig", "Turkey", hour: 21),
            Match(3, "Premier League", "England", hour: 18),
            Match(4, "Premier League", "England", hour: 20),
        };

        var targets = DailyForecastJob.SelectTargets(all, Today, popularCount: 10, maxMatches: 3);

        Assert.Equal(ExpectedCappedIds, targets.Select(m => m.Id));
    }

    // Kayıtlı seçim okunurken: PopularLeagues'te olmayan lig ve listeden çıkarılan popüler takımın maçı düşer.
    [Fact]
    public void IsEligible_FollowsCurrentLeaguesAndPopularTeams()
    {
        var teams = new HashSet<int> { 541 };
        Assert.True(DailyForecastJob.IsEligible(Match(1, "Süper Lig", "Turkey"), null));
        Assert.True(DailyForecastJob.IsEligible(Match(2, "Premier League", "England"), null));
        Assert.False(DailyForecastJob.IsEligible(Match(3, "Premier League", "Armenia"), null));
        Assert.True(DailyForecastJob.IsEligible(TeamMatch(4, "Copa Federación", 900, 541), teams));
        Assert.False(DailyForecastJob.IsEligible(TeamMatch(4, "Copa Federación", 900, 541), new HashSet<int>()));
        Assert.False(DailyForecastJob.IsEligible(TeamMatch(5, "Friendlies Clubs", 541, 901), teams));
    }

    // Öne çıkan kartlarda öncelik: yalnızca Popüler takımlardan birinin oynadığı maç (Süper Lig'in her maçı değil; hazırlık hariç).
    [Fact]
    public void HasPopularTeam_OnlyPopularTeamsCompetitiveMatches()
    {
        var teams = new HashSet<int> { 645, 611 };
        Assert.True(DailyForecastJob.HasPopularTeam(TeamMatch(1, "Süper Lig", 645, 611), teams));   // Galatasaray - Fenerbahçe
        Assert.True(DailyForecastJob.HasPopularTeam(TeamMatch(2, "UEFA Champions League", 900, 645), teams));
        Assert.False(DailyForecastJob.HasPopularTeam(TeamMatch(3, "Süper Lig", 1004, 994), teams)); // Kasımpaşa - Göztepe
        Assert.False(DailyForecastJob.HasPopularTeam(TeamMatch(4, "Friendlies Clubs", 645, 901), teams));
        Assert.False(DailyForecastJob.HasPopularTeam(TeamMatch(5, "Süper Lig", 645, 611), null));
    }

    // "Günün popüler maçları"na seçimde olmasa da eklenen maçlar: o günün kontenjansız maçları, durumdan bağımsız, saat sırasıyla.
    [Fact]
    public void DomesticOfDay_IncludesStartedAndFinishedDomesticMatchesOfThatDayOnly()
    {
        var all = new[]
        {
            Match(1, "Süper Lig", "Turkey", hour: 22, status: "NS"),
            Match(2, "Süper Lig", "Turkey", hour: 20, status: "FT"),       // Biten maç da kalır (Çorum – Amed)
            Match(3, "Süper Lig", "Turkey", hour: 21, status: "2H"),       // Devam eden maç
            Match(4, "Süper Lig", "Turkey", hour: -1, status: "FT"),       // Önceki gün: alınmaz
            Match(5, "Premier League", "England", hour: 18),               // Kontenjanlı lig: seçime bağlı, eklenmez
            TeamMatch(6, "Copa Federación", homeId: 900, awayId: 541, hour: 19),
        };

        var ids = DailyForecastJob.DomesticOfDay(all, Today, new HashSet<int> { 541 }).Select(m => m.Id);

        Assert.Equal(ExpectedDomesticIds, ids);
    }

    // Gece yarısını geçip süren dünkü maçlar: dünün seçimine bakılmaz, popülerlik şartını sağlayanlar alınır; bugünün maçları alınmaz.
    [Fact]
    public void CarriedOverOfDay_TakesYesterdaysEligibleMatchesOnly()
    {
        var all = new[]
        {
            Match(1, "Ligue 1", "France", hour: -2, status: "2H"),               // Popüler lig (kontenjan dışı kalmış olabilir)
            Match(2, "Süper Lig", "Turkey", hour: -1.5, status: "HT"),           // Kontenjansız
            Match(3, "Premier League", "Armenia", hour: -1, status: "1H"),        // Popüler değil: alınmaz
            TeamMatch(4, "Copa Federación", homeId: 900, awayId: 541, hour: -2),  // Popüler takım
            Match(5, "Premier League", "England", hour: 20),                      // Bugünün maçı: alınmaz
        };

        var ids = DailyForecastJob.CarriedOverOfDay(all, Today, new HashSet<int> { 541 }).Select(m => m.Id);

        Assert.Equal(ExpectedCarriedOverIds, ids);
    }

    // Popüler takımın maçı lig popüler olmasa da alınır ve kontenjana sayılmaz; hazırlık maçı alınmaz.
    [Fact]
    public void SelectTargets_IncludesPopularTeamMatches_OutsidePopularCount()
    {
        var all = new[]
        {
            TeamMatch(40, "Copa Federación", homeId: 900, awayId: 541, hour: 21),       // Real Madrid deplasmanda
            TeamMatch(41, "Friendlies Clubs", homeId: 541, awayId: 901, hour: 15),   // hazırlık: alınmaz
            TeamMatch(42, "Copa Federación", homeId: 902, awayId: 903, hour: 19),       // Popüler takım yok: alınmaz
            Match(43, "Premier League", "England", hour: 17),
            Match(44, "La Liga", "Spain", hour: 22),
        };

        var targets = DailyForecastJob.SelectTargets(all, Today, popularCount: 1, popularTeams: new HashSet<int> { 541 });

        Assert.Equal(new[] { 40, 43 }, targets.Select(m => m.Id));
        Assert.Equal(new[] { 40 }, DailyForecastJob.SelectTargets(all, Today, popularCount: 0, new HashSet<int> { 541 }).Select(m => m.Id));
        Assert.Empty(DailyForecastJob.SelectTargets(all, Today, popularCount: 0));
    }

    private static MatchSummary SuperLig(int id, double hour = 20, string status = "NS") => Match(id, "Süper Lig", "Turkey", hour, status);

    [Fact]
    public void SelectTargets_TakesAllSuperLig_ThenPopularLeaguesByRank()
    {
        var all = new[]
        {
            Match(10, "Serie A", "Italy", hour: 18),
            SuperLig(1, hour: 20),
            Match(11, "UEFA Champions League", "World", hour: 22),
            SuperLig(2, hour: 17),
            Match(12, "Premier League", "England", hour: 16),
            Match(13, "La Liga", "Spain", hour: 21),
        };

        var targets = DailyForecastJob.SelectTargets(all, Today, popularCount: 3);

        // Süper Lig saat sırasıyla; popülerler lig sırasıyla: Şampiyonlar Ligi, Premier League, La Liga (Serie A kontenjana girmez).
        Assert.Equal(new[] { 2, 1, 11, 12, 13 }, targets.Select(m => m.Id));
    }

    // Türkiye Kupası maçlarının hepsi alınır ve popüler sayı sınırına girmez.
    [Fact]
    public void SelectTargets_IncludesAllTurkishCupMatches_OutsidePopularCount()
    {
        var all = new[]
        {
            Match(30, "Türkiye Kupası", "Turkey", hour: 15),
            Match(31, "Türkiye Kupası", "Turkey", hour: 18),
            SuperLig(32, hour: 20),
            Match(33, "Premier League", "England", hour: 17),
            Match(34, "La Liga", "Spain", hour: 22),
        };

        var targets = DailyForecastJob.SelectTargets(all, Today, popularCount: 1);

        Assert.Equal(new[] { 30, 31, 32, 33 }, targets.Select(m => m.Id));
    }

    [Fact]
    public void SelectTargets_IgnoresSameNamedLeaguesInOtherCountries()
    {
        var all = new[]
        {
            Match(20, "Premier League", "Armenia"),
            Match(21, "Premier League", "Ethiopia"),
            Match(22, "Ligue 1", "Algeria"),
            Match(23, "Serie A", "Ecuador"),   // Brezilya Serie A artık popüler; aynı adlı başka ülke ligi
            Match(24, "Premier League", "England"),
        };

        var targets = DailyForecastJob.SelectTargets(all, Today, popularCount: 10);

        // Popüler ligde yeterli maç yoksa liste kısa kalır; düşük popülerlikteki liglerle tamamlanmaz.
        Assert.Equal(new[] { 24 }, targets.Select(m => m.Id));
    }

    // Devam eden maç analiz açık olduğu sürece (60. dakikaya kadar) alınır; biten ya da 60'ı geçen maç alınmaz.
    [Fact]
    public void SelectTargets_IncludesLiveMatches_UntilAnalysisCloses()
    {
        var all = new[]
        {
            SuperLig(1, status: "1H"),
            SuperLig(2),
            SuperLig(3, status: "FT"),
            Match(10, "Bundesliga", "Germany", status: "HT"),
            Match(11, "Bundesliga", "Germany"),
            Match(12, "Bundesliga", "Germany", status: "2H") with { Elapsed = 70 },
        };

        var targets = DailyForecastJob.SelectTargets(all, Today, popularCount: 10, now: Day.AddHours(21));

        Assert.Equal(new[] { 1, 2, 10, 11 }, targets.Select(m => m.Id));
    }

    [Fact]
    public void SelectTargets_OnlyMatchesStartingThatDay()
    {
        var all = new[]
        {
            SuperLig(1, hour: -0.5),                          // Önceki gün 23:30 TSİ => dahil değil
            SuperLig(2, hour: 0),                             // 00:00 TSİ => dahil
            SuperLig(3, hour: 23.5),                          // 23:30 TSİ => dahil
            Match(10, "Premier League", "England", hour: 24.5), // Ertesi gün 00:30 => dahil değil
            Match(11, "Premier League", "England", hour: 21),
        };

        var targets = DailyForecastJob.SelectTargets(all, Today, popularCount: 10);

        Assert.Equal(new[] { 2, 3, 11 }, targets.Select(m => m.Id));
    }

    [Theory]
    [InlineData(0, 15, "15 0 * * *")]
    [InlineData(23, 5, "5 23 * * *")]
    public void DailyCron_FromTime(int hour, int minute, string expected)
    {
        Assert.Equal(expected, DailyForecastSchedule.DailyCron(new TimeOnly(hour, minute)));
        Assert.Equal(new TimeOnly(hour, minute), DailyForecastSchedule.TimeOf(expected));
    }

    [Theory]
    [InlineData("15 0,10,14 * * *")] // Günde birkaç kez: panelde tek saat gösterilemez
    [InlineData("0 3 * * 1")]        // Yalnızca pazartesi
    [InlineData("")]
    [InlineData(null)]
    public void TimeOf_NonDailyCron_IsNull(string? cron)
    {
        Assert.Null(DailyForecastSchedule.TimeOf(cron));
    }

    [Fact]
    public void ParseTimes_SortsDedupesAndSkipsInvalid()
    {
        var times = DailyForecastSchedule.ParseTimes(" 12:15,00:15, 25:00, 12:15 ,x, 9:05");

        Assert.Equal(new[] { new TimeOnly(0, 15), new TimeOnly(9, 5), new TimeOnly(12, 15) }, times);
        Assert.Equal("00:15,09:05,12:15", DailyForecastSchedule.Format(times));
        Assert.Equal("daily-forecasts-0905", DailyForecastSchedule.JobId(new TimeOnly(9, 5)));
    }

    [Theory]
    [InlineData("00:15,12:15", "15 0 * * *", new[] { "00:15", "12:15" })] // Times önceliklidir
    [InlineData("", "30 1 * * *", new[] { "01:30" })]                      // Times boş: eski günlük cron saate çevrilir
    [InlineData("", "0 3 * * 1", new string[0])]                            // Günlük olmayan cron: saat listesi yok (legacy job)
    public void Resolve_UsesTimesThenCron(string times, string cron, string[] expected)
    {
        var resolved = DailyForecastSchedule.Resolve(new DailyForecastOptions { Times = times, Cron = cron });

        Assert.Equal(expected, resolved.Select(t => t.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData("England", "Premier League", 5)]
    [InlineData("Armenia", "Premier League", null)]
    [InlineData("World", "UEFA Champions League", 4)]
    [InlineData("Netherlands", "Eredivisie", 1)]
    [InlineData("World", "World Cup", 2)]
    [InlineData("World", "UEFA Nations League", 3)]
    [InlineData("France", "Coupe de France", 16)]
    [InlineData("Turkey", "Süper Lig", 0)]
    [InlineData("Turkey", "Türkiye Kupası", 0)]
    [InlineData("Turkey", "Cup", 0)]
    [InlineData("Italy", "Super Cup", 15)]
    [InlineData("England", "EFL Trophy", 17)]
    [InlineData("Egypt", "Super Cup", null)]
    [InlineData("England", "Cup", null)]
    [InlineData("Kosovo", "Superliga", null)]
    public void PopularLeagues_UsesCountryAndLeague(string country, string league, int? expected)
    {
        Assert.Equal(expected, PopularLeagues.Rank(Match(1, league, country)));
    }
}

// Açılışta kaçan gece analizinin telafisi (DailyForecastCatchUpService.MissedRun). Saatler İstanbul (+03:00).
public class DailyForecastCatchUpTests
{
    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
    private static readonly IReadOnlyList<TimeOnly> Times = [new(0, 15), new(12, 15)];
    private static DateTimeOffset At(int day, int hour, int minute) => new(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(3));

    [Fact]
    public void MissedRun_ReturnsLatestPassedSlot_WhenNoRunSinceThen()
    {
        // 13:00'te açıldı; son çalışma dün 12:15 => bugünün 12:15'i kaçmış (00:15 de kaçmış ama tek telafi yeter).
        Assert.Equal(At(4, 12, 15), DailyForecastCatchUpService.MissedRun(Times, Istanbul, At(4, 13, 0), At(3, 12, 16)));
        // Hiç çalışma kaydı yok.
        Assert.Equal(At(4, 0, 15), DailyForecastCatchUpService.MissedRun(Times, Istanbul, At(4, 9, 0), null));
    }

    [Fact]
    public void MissedRun_ReturnsNull_WhenRunAfterSlotExists()
    {
        Assert.Null(DailyForecastCatchUpService.MissedRun(Times, Istanbul, At(4, 13, 0), At(4, 12, 15)));
        // Elle çalıştırma da sayılır (planlı saatten sonra başladıysa).
        Assert.Null(DailyForecastCatchUpService.MissedRun(Times, Istanbul, At(4, 9, 0), At(4, 8, 30)));
    }

    [Fact]
    public void MissedRun_ReturnsNull_BeforeFirstSlotOfTheDay()
    {
        // 00:10: bugünün ilk saati (00:15) gelmedi; dünün 12:15'i kaçmış olsa da bugünün maçlarını kapsamaz.
        Assert.Null(DailyForecastCatchUpService.MissedRun(Times, Istanbul, At(4, 0, 10), At(3, 0, 15)));
    }
}
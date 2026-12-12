using System.Globalization;
using System.Text;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Referees;

/*
 * Hakemin bu sezon bu ligde yönettiği maçların maç türüne göre özeti (derbi / zirve, büyük – küçük, küçük – küçük).
 * - Kaynak yalnızca API-Football: ligin sezon maçları (hakem adı, skor; lig başına 12 saatte tek istek) ve hakemin son
 *   MaxFixtures maçının olayları (kart, penaltı; maç başına 30 gün önbellek, 20'şerli tek istek). AI çağrılmaz.
 * - Hakem adı eşleşmesi: soyadı aynı ve ilk adın baş harfi aynı ("Fatih Tokail" ~ "F. Tokail"); aksan / büyük harf yok sayılır.
 * - Maç türü güncel puan durumundan: ilk BigRank büyük, alt yarı küçük takım. Sezon içinde sıralar değiştiği için yaklaşıktır;
 *   sırası bilinmeyen takımın maçı yalnızca "tümü"nde sayılır.
 * - "Üst sıradaki" takım puan durumunda daha yukarıdaki takımdır; kart ve penaltı dağılımı hakemin büyük / küçük takıma
 *   tutumunu gösterir.
 */
public static class RefereeRecordBuilder
{
    public const int BigRank = 4;
    public const int MaxFixtures = 20;

    /// <summary>
    /// Maçın hakeminin bu sezonki özetini API-Football'dan yükler.
    /// </summary>
    /// <remarks>
    /// Hakem, lig ya da sezon bilinmiyorsa veya hakemin bu ligde bitmiş maçı yoksa null döner.
    /// </remarks>
    /// <param name="odds">API-Football sağlayıcısı.</param>
    /// <param name="match">Maç.</param>
    /// <param name="standings">Ligin puan durumu (maç türü için); yoksa yalnızca "tümü" hesaplanır.</param>
    /// <param name="ct">İptal belirteci.</param>
    /// <returns>Hakem özeti veya null.</returns>
    public static async Task<RefereeRecord?> LoadAsync(IOddsProvider odds, MatchSummary match, LeagueStandings? standings, CancellationToken ct)
    {
        if (match.Referee is not { } referee || match.LeagueId is not { } league || match.Season is not { } season)
            return null;

        var fixtures = (await odds.GetSeasonFixturesAsync(league, season, ct) ?? [])
            .Where(f => f.FixtureId != match.Id && f.Kickoff < match.Kickoff && f.Referee is { } r && SameReferee(r, referee))
            .OrderByDescending(f => f.Kickoff)
            .Take(MaxFixtures)
            .ToList();
        if (fixtures.Count == 0)
            return null;

        var discipline = await odds.GetFixtureDisciplineAsync(fixtures.Select(f => f.FixtureId).ToList(), ct) ?? [];

        return Build(match, referee, fixtures, discipline, standings);
    }

    /// <summary>
    /// Hakemin maçlarından maç türüne göre özet çıkarır.
    /// </summary>
    /// <param name="match">Bu maç (türü için).</param>
    /// <param name="referee">Hakem adı.</param>
    /// <param name="fixtures">Hakemin bitmiş maçları.</param>
    /// <param name="discipline">Maçların kart / penaltı sayıları (bulunanlar).</param>
    /// <param name="standings">Puan durumu; yoksa yalnızca "tümü".</param>
    /// <returns>Özet; maç yoksa null.</returns>
    public static RefereeRecord? Build(MatchSummary match, string referee, IReadOnlyList<RefereeFixture> fixtures,
        IReadOnlyList<FixtureDiscipline> discipline, LeagueStandings? standings)
    {
        if (fixtures.Count == 0)
            return null;

        var ranks = (standings?.Rows ?? [])
            .Where(r => r.TeamId is not null)
            .GroupBy(r => r.TeamId!.Value)
            .ToDictionary(g => g.Key, g => g.First().Rank);
        var teamCount = standings?.Rows.Count ?? 0;
        var cards = discipline.GroupBy(d => d.FixtureId).ToDictionary(g => g.Key, g => g.First());

        int? RankOf(int? teamId) => teamId is { } id && ranks.TryGetValue(id, out var rank) ? rank : null;
        var rows = fixtures
            .Select(f => new Row(f, Category(RankOf(f.HomeTeamId), RankOf(f.AwayTeamId), teamCount), StrongerHome(RankOf(f.HomeTeamId), RankOf(f.AwayTeamId)),
                cards.GetValueOrDefault(f.FixtureId)))
            .ToList();

        var categories = new List<RefereeCategoryStats> { Stats(RefereeCategories.All, rows) };
        foreach (var category in new[] { RefereeCategories.TopClash, RefereeCategories.BigVsSmall, RefereeCategories.SmallVsSmall })
        {
            var inCategory = rows.Where(r => r.Category == category).ToList();
            if (inCategory.Count > 0)
                categories.Add(Stats(category, inCategory));
        }

        var matchCategory = Category(RankOf(match.HomeTeamId), RankOf(match.AwayTeamId), teamCount);

        return new RefereeRecord(referee, standings?.League ?? match.League, matchCategory, categories);
    }

    /// <summary>
    /// İki takımın sırasından maç türü.
    /// </summary>
    /// <param name="home">Ev sahibinin sırası.</param>
    /// <param name="away">Deplasman takımının sırası.</param>
    /// <param name="teamCount">Ligdeki takım sayısı.</param>
    /// <returns>Maç türü; sıralardan biri bilinmiyorsa ya da türe girmiyorsa null.</returns>
    public static string? Category(int? home, int? away, int teamCount)
    {
        if (home is not { } h || away is not { } a || teamCount < BigRank * 2)
            return null;

        bool Big(int rank) => rank <= BigRank;
        bool Small(int rank) => rank > teamCount / 2;

        return (Big(h), Big(a), Small(h), Small(a)) switch
        {
            (true, true, _, _) => RefereeCategories.TopClash,
            (true, _, _, true) or (_, true, true, _) => RefereeCategories.BigVsSmall,
            (_, _, true, true) => RefereeCategories.SmallVsSmall,
            _ => null
        };
    }

    /// <summary>
    /// Aynı hakem mi: soyadı (son parça) aynı ve ilk parçaların baş harfi aynı; aksan ve büyük / küçük harf yok sayılır.
    /// </summary>
    /// <param name="a">Birinci ad ("Fatih Tokail").</param>
    /// <param name="b">İkinci ad ("F. Tokail").</param>
    /// <returns>Aynı kişi görünüyorsa true.</returns>
    public static bool SameReferee(string a, string b)
    {
        var (x, y) = (Tokens(a), Tokens(b));

        return x.Length > 0 && y.Length > 0 && x[^1] == y[^1] && x[0][0] == y[0][0];
    }

    private sealed record Row(RefereeFixture Fixture, string? Category, bool? StrongerHome, FixtureDiscipline? Discipline);

    private static bool? StrongerHome(int? home, int? away) =>
        home is { } h && away is { } a && h != a ? h < a : null;

    private static RefereeCategoryStats Stats(string category, IReadOnlyList<Row> rows)
    {
        var scored = rows.Where(r => r.Fixture.HomeGoals is not null && r.Fixture.AwayGoals is not null).ToList();
        var withCards = rows.Where(r => r.Discipline is not null).ToList();
        var ranked = scored.Where(r => r.StrongerHome is not null).ToList();
        var rankedCards = withCards.Where(r => r.StrongerHome is not null).ToList();

        // Üst sıradaki takımın gözünden (atılan, yenen).
        (int For, int Against) Goals(Row r) => r.StrongerHome == true
            ? (r.Fixture.HomeGoals!.Value, r.Fixture.AwayGoals!.Value)
            : (r.Fixture.AwayGoals!.Value, r.Fixture.HomeGoals!.Value);

        (int Stronger, int Weaker) Side(Row r, Func<FixtureDiscipline, int> home, Func<FixtureDiscipline, int> away) => r.StrongerHome == true
            ? (home(r.Discipline!), away(r.Discipline!))
            : (away(r.Discipline!), home(r.Discipline!));

        return new RefereeCategoryStats(
            category,
            rows.Count,
            Average(scored, r => r.Fixture.HomeGoals!.Value + r.Fixture.AwayGoals!.Value),
            Average(withCards, r => r.Discipline!.HomeYellow + r.Discipline!.AwayYellow),
            Average(withCards, r => r.Discipline!.HomeRed + r.Discipline!.AwayRed),
            Average(withCards, r => r.Discipline!.HomePenalties + r.Discipline!.AwayPenalties),
            ranked.Count(r => Goals(r).For > Goals(r).Against),
            ranked.Count(r => Goals(r).For == Goals(r).Against),
            ranked.Count(r => Goals(r).For < Goals(r).Against),
            Average(rankedCards, r => Side(r, d => d.HomeYellow, d => d.AwayYellow).Stronger),
            Average(rankedCards, r => Side(r, d => d.HomeYellow, d => d.AwayYellow).Weaker),
            rankedCards.Count == 0 ? null : rankedCards.Sum(r => Side(r, d => d.HomePenalties, d => d.AwayPenalties).Stronger),
            rankedCards.Count == 0 ? null : rankedCards.Sum(r => Side(r, d => d.HomePenalties, d => d.AwayPenalties).Weaker));
    }

    private static double? Average(IReadOnlyList<Row> rows, Func<Row, int> value) =>
        rows.Count == 0 ? null : Math.Round(rows.Average(value), 2);

    private static string[] Tokens(string name)
    {
        var d = name.Replace('ı', 'i').Replace('İ', 'I').Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        }

        return sb.ToString().Split([' ', '.', '-', '\''], StringSplitOptions.RemoveEmptyEntries);
    }
}
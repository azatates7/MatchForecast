using System.Globalization;
using System.Text;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Logging;

namespace MatchForecast.Api.Services.Referees;

/*
 * Hakemin bu sezon bu ligde yönettiği maçların maç türüne göre özeti: büyük maç (güçlü – güçlü), güçlü – orta, güçlü – zayıf, orta – orta, orta – zayıf, zayıf – zayıf.
 * - Kaynak yalnızca API-Football: ligin sezon maçları (hakem adı, skor; lig başına 12 saatte tek istek) ve hakemin son MaxFixtures maçının olayları (kart, penaltı; maç başına 30 gün önbellek, 20'şerli tek istek). AI çağrılmaz.
 * - Hakem adı eşleşmesi: soyadı aynı ve ilk adın baş harfi aynı ("Fatih Tokail" ~ "F. Tokail"); aksan / büyük harf yok sayılır.
 * - Takım gücü TeamStrength'ten: ulusal ligde güçlü takım listesi ve küme düşme hattı, Avrupa kupalarında UEFA kulüp sıralaması (popüler lig kulübü maça göre yükseltilir, TeamStrength.AdjustPair), milli takımlarda FIFA sıralaması. Puan durumu güncel olduğu için eski maçlarda yaklaşıktır; gücü bilinmeyen takımın maçı yalnızca "tümü"nde sayılır.
 * - "Üst" takım seviyesi yüksek olan, aynı seviyede puan durumu / sıralamada yukarıdaki takımdır; kart ve penaltı dağılımı hakemin güçlü / zayıf takıma tutumunu gösterir.
 * - Ev sahibi / deplasman dağılımı (sonuç, sarı kart, penaltı) takım gücünden bağımsızdır; hakemin iç saha avantajına tutumunu gösterir.
 * - Hakemin bu sezon bu turnuvada MinFixtures'tan az maçı varsa önce ülkenin üst liginde bu sezon yönettiği maçlar (kupa / alt lig maçı: Türkiye Kupası => Süper Lig), hâlâ azsa önceki sezonun maçları eklenir; bilinen lig ve hakemde özet boş kalmasın. Başlıkta kullanılan ligler yazılır ("Ziraat Türkiye Kupası · Süper Lig").
 * - Kart / penaltı olayları alınamazsa (kota, dakikalık sınır) özet yine sonuçlarla döner; kart sütunları boş kalır (fail-open). Önceki sezon da alınamazsa bu sezonla devam edilir.
 */
public static class RefereeRecordBuilder
{
    public const int MaxFixtures = 20;

    /// <summary>
    /// Bu sezonki maç sayısı bundan azsa önceki sezonun maçları da eklenir.
    /// </summary>
    public const int MinFixtures = 5;

    private static readonly string[] CategoryOrder =
    [
        RefereeCategories.BigMatch, RefereeCategories.StrongVsAverage, RefereeCategories.StrongVsWeak,
        RefereeCategories.AverageVsAverage, RefereeCategories.AverageVsWeak, RefereeCategories.WeakVsWeak
    ];

    /// <summary>
    /// Maçın hakeminin bu sezonki özetini API-Football'dan yükler.
    /// </summary>
    /// <remarks>
    /// Hakem, lig ya da sezon bilinmiyorsa veya hakemin bu ligde (bu ve önceki sezon) bitmiş maçı yoksa null döner.
    /// </remarks>
    /// <param name="odds">API-Football sağlayıcısı.</param>
    /// <param name="match">Maç.</param>
    /// <param name="standings">Ligin puan durumu (takım gücü için); yoksa yalnızca güçlü takım listesi ve sıralamalar kullanılır.</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <param name="logger">Önceki sezon / kart olayları alınamazsa uyarı için; yoksa sessizce devam edilir.</param>
    /// <returns>Hakem özeti veya null.</returns>
    public static async Task<RefereeRecord?> LoadAsync(IOddsProvider odds, MatchSummary match, LeagueStandings? standings, CancellationToken cancellationToken,
        ILogger? logger = null)
    {
        if (match.Referee is not { } referee || match.LeagueId is not { } league || match.Season is not { } season)
            return null;

        var fixtures = RefereeFixtures(await odds.GetSeasonFixturesAsync(league, season, cancellationToken), match, referee);
        var leagues = new List<string> { match.League };

        // Kupa / alt lig maçında hakemin bu turnuvadaki maçı azdır: ülkenin üst liginde bu sezon yönettiği maçlar eklenir (ör. Türkiye Kupası => Süper Lig).
        if (fixtures.Count < MinFixtures && TopLeagues.TryGetValue(match.Country, out var top) && top.Id != league)
        {
            var added = await TryFixturesAsync(odds, top.Id, season, match, referee, logger, cancellationToken);
            if (added.Count > 0)
            {
                fixtures = [.. fixtures, .. added];
                leagues.Add(top.Name);
            }
        }

        // Hâlâ azsa (sezon başı, lige yeni gelen hakem) önceki sezonun maçları da eklenir.
        if (fixtures.Count < MinFixtures)
            fixtures = [.. fixtures, .. await TryFixturesAsync(odds, league, season - 1, match, referee, logger, cancellationToken)];

        fixtures = [.. fixtures.OrderByDescending(f => f.Kickoff).Take(MaxFixtures)];
        if (fixtures.Count == 0)
            return null;

        IReadOnlyList<FixtureDiscipline> discipline = [];
        try
        {
            discipline = await odds.GetFixtureDisciplineAsync(fixtures.Select(f => f.FixtureId).ToList(), cancellationToken) ?? [];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "Referee record: card events unavailable for fixture {FixtureId}; summary built from results only", match.Id);
        }

        var record = Build(match, referee, fixtures, discipline, standings);

        return record is not null && leagues.Count > 1 ? record with { League = string.Join(" · ", leagues) } : record;
    }

    /// <summary>
    /// Ülkenin üst ligi (API-Football ülke adı =&gt; lig numarası ve adı); kupa ya da alt lig maçında hakemin bu ligdeki maçları da kullanılır.
    /// </summary>
    private static readonly Dictionary<string, (int Id, string Name)> TopLeagues = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Turkey"] = (203, "Süper Lig"), ["England"] = (39, "Premier League"), ["Spain"] = (140, "La Liga"), ["Italy"] = (135, "Serie A"),
        ["Germany"] = (78, "Bundesliga"), ["France"] = (61, "Ligue 1"), ["Netherlands"] = (88, "Eredivisie"), ["Portugal"] = (94, "Primeira Liga"),
        ["Belgium"] = (144, "Jupiler Pro League"), ["Scotland"] = (179, "Premiership"), ["Greece"] = (197, "Super League 1"), ["Austria"] = (218, "Bundesliga"),
        ["Switzerland"] = (207, "Super League"), ["Denmark"] = (119, "Superliga"), ["Sweden"] = (113, "Allsvenskan"), ["Norway"] = (103, "Eliteserien"),
        ["Poland"] = (106, "Ekstraklasa"), ["Czech-Republic"] = (345, "Czech Liga"), ["Saudi-Arabia"] = (307, "Pro League"), ["USA"] = (253, "Major League Soccer"),
        ["Brazil"] = (71, "Serie A"), ["Argentina"] = (128, "Liga Profesional")
    };

    /// <summary>
    /// Bir lig ve sezondan hakemin maçları; alınamazsa boş liste (uyarı loglanır).
    /// </summary>
    /// <param name="odds">API-Football sağlayıcısı.</param>
    /// <param name="league">Lig numarası.</param>
    /// <param name="season">Sezon.</param>
    /// <param name="match">Bu maç.</param>
    /// <param name="referee">Hakem adı.</param>
    /// <param name="logger">Uyarı için; yoksa sessizce boş döner.</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Hakemin maçları.</returns>
    private static async Task<List<RefereeFixture>> TryFixturesAsync(IOddsProvider odds, int league, int season, MatchSummary match, string referee,
        ILogger? logger, CancellationToken cancellationToken)
    {
        try
        {
            return RefereeFixtures(await odds.GetSeasonFixturesAsync(league, season, cancellationToken), match, referee);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "Referee record: fixtures unavailable for league {League} season {Season}", league, season);

            return [];
        }
    }

    /// <summary>
    /// Sezon maçlarından bu hakemin bu maçtan önceki maçları.
    /// </summary>
    /// <param name="season">Ligin sezon maçları (null olabilir).</param>
    /// <param name="match">Bu maç.</param>
    /// <param name="referee">Hakem adı.</param>
    /// <returns>Hakemin maçları.</returns>
    private static List<RefereeFixture> RefereeFixtures(IReadOnlyList<RefereeFixture>? season, MatchSummary match, string referee) =>
        (season ?? [])
            .Where(f => f.FixtureId != match.Id && f.Kickoff < match.Kickoff && f.Referee is { } r && SameReferee(r, referee))
            .ToList();

    /// <summary>
    /// Hakemin maçlarından maç türüne göre özet çıkarır.
    /// </summary>
    /// <param name="match">Bu maç (türü için).</param>
    /// <param name="referee">Hakem adı.</param>
    /// <param name="fixtures">Hakemin bitmiş maçları.</param>
    /// <param name="discipline">Maçların kart / penaltı sayıları (bulunanlar).</param>
    /// <param name="standings">Puan durumu (takım gücü için); yoksa null.</param>
    /// <returns>Özet; maç yoksa null.</returns>
    public static RefereeRecord? Build(MatchSummary match, string referee, IReadOnlyList<RefereeFixture> fixtures,
        IReadOnlyList<FixtureDiscipline> discipline, LeagueStandings? standings)
    {
        if (fixtures.Count == 0)
            return null;

        var tierOf = TeamStrength.Classifier(match, standings);
        var cards = discipline.GroupBy(d => d.FixtureId).ToDictionary(g => g.Key, g => g.First());

        var rows = fixtures
            .Select(f =>
            {
                var (home, away) = TeamStrength.AdjustPair(tierOf(f.HomeTeamId, f.HomeTeam), tierOf(f.AwayTeamId, f.AwayTeam));

                return new Row(f, Category(home, away), StrongerHome(home, away), cards.GetValueOrDefault(f.FixtureId));
            })
            .ToList();

        var categories = new List<RefereeCategoryStats> { Stats(RefereeCategories.All, rows) };
        foreach (var category in CategoryOrder)
        {
            var inCategory = rows.Where(r => r.Category == category).ToList();
            if (inCategory.Count > 0)
                categories.Add(Stats(category, inCategory));
        }

        var (matchHome, matchAway) = TeamStrength.AdjustPair(tierOf(match.HomeTeamId, match.HomeTeam), tierOf(match.AwayTeamId, match.AwayTeam));
        var matchCategory = Category(matchHome, matchAway);

        return new RefereeRecord(referee, standings?.League ?? match.League, matchCategory, categories);
    }

    /// <summary>
    /// İki takımın gücünden maç türü (sıra önemsiz: güçlü – zayıf ile zayıf – güçlü aynı tür).
    /// </summary>
    /// <param name="home">Ev sahibinin gücü.</param>
    /// <param name="away">Deplasman takımının gücü.</param>
    /// <returns>Maç türü; takımlardan birinin gücü bilinmiyorsa null.</returns>
    public static string? Category(TeamStrength.TeamTier? home, TeamStrength.TeamTier? away)
    {
        if (home is null || away is null)
            return null;

        var (a, b) = home.Level <= away.Level ? (home.Level, away.Level) : (away.Level, home.Level);

        return (a, b) switch
        {
            (TeamStrength.Tier.Strong, TeamStrength.Tier.Strong) => RefereeCategories.BigMatch,
            (TeamStrength.Tier.Strong, TeamStrength.Tier.Average) => RefereeCategories.StrongVsAverage,
            (TeamStrength.Tier.Strong, TeamStrength.Tier.Weak) => RefereeCategories.StrongVsWeak,
            (TeamStrength.Tier.Average, TeamStrength.Tier.Average) => RefereeCategories.AverageVsAverage,
            (TeamStrength.Tier.Average, TeamStrength.Tier.Weak) => RefereeCategories.AverageVsWeak,
            _ => RefereeCategories.WeakVsWeak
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

    // Üst takım ev sahibi mi: önce seviye, eşitse puan durumu / sıralama; ikisi de eşit ya da bilinmiyorsa null.
    private static bool? StrongerHome(TeamStrength.TeamTier? home, TeamStrength.TeamTier? away)
    {
        if (home is null || away is null)
            return null;

        if (home.Level != away.Level)
            return home.Level < away.Level;

        return home.Order != away.Order && home.Order != int.MaxValue && away.Order != int.MaxValue ? home.Order < away.Order : null;
    }

    private static RefereeCategoryStats Stats(string category, IReadOnlyList<Row> rows)
    {
        var scored = rows.Where(r => r.Fixture.HomeGoals is not null && r.Fixture.AwayGoals is not null).ToList();
        var withCards = rows.Where(r => r.Discipline is not null).ToList();
        var ranked = scored.Where(r => r.StrongerHome is not null).ToList();
        var rankedCards = withCards.Where(r => r.StrongerHome is not null).ToList();

        // Üst takımın gözünden (atılan, yenen).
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
            rankedCards.Count == 0 ? null : rankedCards.Sum(r => Side(r, d => d.HomePenalties, d => d.AwayPenalties).Weaker),
            scored.Count(r => r.Fixture.HomeGoals > r.Fixture.AwayGoals),
            scored.Count(r => r.Fixture.HomeGoals == r.Fixture.AwayGoals),
            scored.Count(r => r.Fixture.HomeGoals < r.Fixture.AwayGoals),
            Average(withCards, r => r.Discipline!.HomeYellow),
            Average(withCards, r => r.Discipline!.AwayYellow),
            withCards.Count == 0 ? null : withCards.Sum(r => r.Discipline!.HomePenalties),
            withCards.Count == 0 ? null : withCards.Sum(r => r.Discipline!.AwayPenalties));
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
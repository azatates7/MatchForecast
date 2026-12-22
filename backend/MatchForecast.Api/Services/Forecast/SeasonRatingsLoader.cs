using MatchForecast.Api.Options;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * SeasonRatings için ligin maçlarını ve istatistiklerini API-Football'dan yükler.
 * - Lig maçı: ligin bu ve önceki sezonu. Maç istatistikleri 20'şerli isteklerle bir kez alınıp saklanır (lig başına ilk seferde en çok ~40 istek, sonra günde 1-2).
 * - Kupa / Avrupa maçı: iki takımın kendi ligi, son lig maçından (TeamRecentMatch.LeagueId) bulunur; istatistik istenmez.
 */
public static class SeasonRatingsLoader
{
    // API-Football'da uluslararası turnuvaların ülkesi.
    private const string International = "World";

    /// <summary>
    /// Maçın veriye dayalı beklentisini yükler ve hesaplar.
    /// </summary>
    /// <param name="odds">API-Football sağlayıcısı.</param>
    /// <param name="match">Maç.</param>
    /// <param name="homeRecent">Ev sahibinin son maçları (kendi ligi için).</param>
    /// <param name="awayRecent">Deplasman takımının son maçları (kendi ligi için).</param>
    /// <param name="opt">Tahmin ayarları.</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Beklenti; veri yetersizse null.</returns>
    public static async Task<GoalBaseline?> LoadAsync(IOddsProvider odds, MatchSummary match, IReadOnlyList<TeamRecentMatch> homeRecent,
        IReadOnlyList<TeamRecentMatch> awayRecent, ForecastOptions opt, CancellationToken cancellationToken)
    {
        if (match.LeagueId is not { } league || match.Season is not { } season)
            return null;

        if (match.Country != International && ApiFootballOddsProvider.IsLeagueRound(match.Round) != false)
        {
            var (current, previous) = await SeasonsAsync(odds, league, season, cancellationToken);
            var stats = new Dictionary<int, FixtureStats>();
            foreach (var (year, fixtures) in new[] { (season - 1, previous), (season, current) })
                foreach (var s in fixtures.Count == 0 ? [] : await odds.GetSeasonStatsAsync(league, year, fixtures, cancellationToken) ?? [])
                    stats[s.FixtureId] = s;

            return SeasonRatings.ForLeague(match, current, previous, stats, opt);
        }

        var home = await RatingAsync(odds, match.HomeTeamId, homeRecent, match.Kickoff, cancellationToken);
        var away = await RatingAsync(odds, match.AwayTeamId, awayRecent, match.Kickoff, cancellationToken);

        return home is { } h && away is { } a ? SeasonRatings.ForCup(h, a) : null;
    }

    // Takımın kendi ligindeki Elo'su + lig farkı; ligi bilinmiyorsa null.
    private static async Task<double?> RatingAsync(IOddsProvider odds, int? teamId, IReadOnlyList<TeamRecentMatch> recent, DateTimeOffset kickoff,
        CancellationToken cancellationToken)
    {
        var last = recent.Where(m => m.IsLeague == true && m.LeagueId is not null && m.Season is not null && m.Kickoff < kickoff)
            .OrderByDescending(m => m.Kickoff).FirstOrDefault();
        if (teamId is not { } id || last is null || LeagueStrength.Offset(last.LeagueId!.Value) is not { } offset)
            return null;

        var (current, previous) = await SeasonsAsync(odds, last.LeagueId.Value, last.Season!.Value, cancellationToken);

        return SeasonRatings.Elo(current, previous, kickoff).TryGetValue(id, out var rating) ? rating + offset : null;
    }

    private static async Task<(IReadOnlyList<RefereeFixture> Current, IReadOnlyList<RefereeFixture> Previous)> SeasonsAsync(IOddsProvider odds, int league, int season,
        CancellationToken cancellationToken)
    {
        var current = await odds.GetSeasonFixturesAsync(league, season, cancellationToken) ?? [];
        var previous = await odds.GetSeasonFixturesAsync(league, season - 1, cancellationToken) ?? [];

        return (current, previous);
    }
}

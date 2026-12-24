using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Ulusal kupa maçında takımın yedek kadroyla çıkma ihtimali (düşük / orta / yüksek).
 * - Resmi 11 açıklandıysa ondan: dinlendirilen düzenli oyuncu sayısı.
 * - Açıklanmadıysa nedenlerin puanından: rakip alt ligden (2), birkaç gün sonra maç var (1), o maç Avrupa kupası (1), son iki haftada çok maç (1), erken tur (1); derbi 2 puan düşürür.
 * - Muhtemel 11'de düzenli oyuncu eksikse (sakat ve cezalılar hariç) seviye en az orta, 4 ve üzerinde yüksek olur. Muhtemel 11 seviyeyi düşürmez: çoğu zaman son maçın 11'idir.
 * Yalnızca bilgidir, sayıya katılmaz: geçmiş kupa maçlarında alt lig takımına karşı ve yakın maçı varken üst lig takımları daha çok gol yedi (71 maç), ama fark gol beklentisini değiştirecek kadar güvenilir değil.
 */
public static class CupRotations
{
    public const string LowerLeagueOpponent = "LowerLeagueOpponent";
    public const string NextMatchSoon = "NextMatchSoon";
    public const string EuropeanNext = "EuropeanNext";
    public const string Busy = "Busy";
    public const string EarlyRound = "EarlyRound";
    public const string OfficialLineup = "OfficialLineup";

    public const string ProbableLineup = "ProbableLineup";

    private const double LeagueGap = 100;
    private const int ManyRested = 4;
    private static readonly TimeSpan Soon = TimeSpan.FromDays(4.5);
    private static readonly TimeSpan SameMatch = TimeSpan.FromMinutes(30);

    /// <summary>
    /// İki takımın yedek kadro ihtimali.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="home">Ev sahibi.</param>
    /// <param name="away">Deplasman takımı.</param>
    /// <param name="derby">Büyük rekabet mi (Derbies).</param>
    /// <returns>İki satır; ulusal kupa maçı değilse boş.</returns>
    public static IReadOnlyList<CupRotation> Of(MatchSummary match, InsightSide home, InsightSide away, bool derby) =>
        match.Country == "World" || ApiFootballOddsProvider.IsLeagueRound(match.Round) != false || match.LeagueId is not { } league || VenueEffect.IsSuperCup(league)
            ? []
            : [Row(match, home, away, derby), Row(match, away, home, derby)];

    private static CupRotation Row(MatchSummary match, InsightSide side, InsightSide opponent, bool derby)
    {
        if (side.RestedRegulars is { } rested)
            return new CupRotation(side.Team, rested >= ManyRested ? InsightLevels.High : rested > 0 ? InsightLevels.Medium : InsightLevels.Low, [OfficialLineup], rested);

        var reasons = new List<string>();
        var score = derby ? -2 : 0;
        if (IsLowerLeague(side, opponent, match))
        {
            reasons.Add(LowerLeagueOpponent);
            score += 2;
        }

        var next = side.Next.Where(m => m.Kickoff > match.Kickoff + SameMatch).OrderBy(m => m.Kickoff).FirstOrDefault();
        if (next is not null && next.Kickoff - match.Kickoff <= Soon)
        {
            var european = next.Competition.StartsWith("UEFA", StringComparison.OrdinalIgnoreCase);
            reasons.Add(european ? EuropeanNext : NextMatchSoon);
            score += european ? 2 : 1;
        }

        if (side.Recent.Count(m => m.Kickoff < match.Kickoff - SameMatch && m.Kickoff >= match.Kickoff.AddDays(-MatchNotes.BusyDays)) >= MatchNotes.BusyMatches)
        {
            reasons.Add(Busy);
            score++;
        }

        // "Quarter-finals", "Semi-finals" ve "Final" hariç turlar.
        if (match.Round is { } round && !round.Contains("final", StringComparison.OrdinalIgnoreCase))
        {
            reasons.Add(EarlyRound);
            score++;
        }

        var missing = side.ProbableRested is > 0 ? side.ProbableRested : null;
        if (missing is not null)
            reasons.Insert(0, ProbableLineup);

        return new CupRotation(side.Team, score >= 4 || missing >= ManyRested ? InsightLevels.High : score >= 2 || missing is not null ? InsightLevels.Medium : InsightLevels.Low,
            reasons, missing);
    }

    // Rakibin ligi listede yoksa (bölgesel lig): üst lig takımının ulusal kupadaki rakibi son maçlarında o ligde oynamadıysa alt ligdendir.
    private static bool IsLowerLeague(InsightSide side, InsightSide opponent, MatchSummary match)
    {
        if (Strength(side, match) - Strength(opponent, match) is { } gap)
            return gap >= LeagueGap;

        return RecentForm.LastLeagueMatch(side.Recent, match.Kickoff)?.LeagueId is { } league && LeagueStrength.IsTop(league)
            && opponent.Recent.Count > 0 && opponent.Recent.All(m => m.LeagueId != league);
    }

    private static double? Strength(InsightSide side, MatchSummary match) =>
        RecentForm.LastLeagueMatch(side.Recent, match.Kickoff)?.LeagueId is { } league ? LeagueStrength.Offset(league) : null;
}

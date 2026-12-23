using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Referees;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Ligin bu ve önceki sezon bitmiş maçlarından gol, korner, sarı kart ve ilk yarı golü beklentisi (GoalBaseline).
 * - Son maçlar daha ağır: maçın ağırlığı GoalBaselineHalfLifeDays günde yarıya iner. Önceki sezon da girer, ağırlığı kendiliğinden düşer.
 * - xG: maçın golü yerine (1 - GoalBaselineXgWeight) × gol + GoalBaselineXgWeight × xG sayılır; xG'si olmayan maçta yalnızca gol.
 * - Hücum / savunma oranı: takımın attığı (yediği), o sahadaki lig ortalamasına bölünür; az maçta 1'e çekilir (GoalBaselineShrinkMatches).
 * - Rakip gücü: aynı maçlardan Elo hesaplanır; beklenti, Elo'dan çıkan beklentiyle GoalBaselineEloWeight oranında (geometrik) karıştırılır.
 * - Hakem: sarı kart beklentisi, hakemin aynı ligde yönettiği maçların ortalamasıyla da çarpılır (takımlarla aynı yumuşatma, StatsShrinkMatches).
 * - Kupa ve Avrupa maçı: takımların kendi ligindeki Elo'su lig farkıyla (LeagueStrength) karşılaştırılır; korner ve kart hesaplanmaz.
 * Katsayılar 5 ligin 2025-26 maçlarıyla seçildi, 2026-27 maçlarıyla doğrulandı (docs/forecast-model.md).
 */
public static class SeasonRatings
{
    private const double StartRating = 1500;
    // Lige yeni çıkan takım ortalamanın biraz altında başlar.
    private const double PromotedRating = 1420;
    private const double HomeAdvantage = 60;
    private const double KFactor = 20;
    // Yeni sezonda puanın bu kadarı ortalamaya döner (transferler).
    private const double SeasonRegression = 0.33;
    // Bu kadar Elo farkı, gol beklentisini 10 katına çıkarır (300 puan ≈ 2 kat).
    private const double GoalScale = 1000;
    // Kupa maçında takımların liglerinden bağımsız ortalama goller.
    private const double CupHomeGoals = 1.55;
    private const double CupAwayGoals = 1.25;

    private static readonly TimeSpan SameMatch = TimeSpan.FromMinutes(30);

    private sealed record Played(int Id, double Weight, int Home, int Away, int HomeGoals, int AwayGoals, int? FirstHalf, bool SameReferee);

    /// <summary>
    /// Lig maçı için beklentileri hesaplar.
    /// </summary>
    /// <param name="match">Maç; yalnızca başlama saatinden önceki maçlar sayılır.</param>
    /// <param name="current">Ligin bu sezon bitmiş maçları.</param>
    /// <param name="previous">Ligin önceki sezon bitmiş maçları; yoksa boş.</param>
    /// <param name="stats">Maç numarasına göre istatistikler; eksik olabilir.</param>
    /// <param name="opt">Tahmin ayarları.</param>
    /// <returns>Beklenti; takım numarası yoksa, takımlardan birinin maçı yoksa ya da ligde yeterli maç yoksa null.</returns>
    public static GoalBaseline? ForLeague(MatchSummary match, IReadOnlyList<RefereeFixture> current, IReadOnlyList<RefereeFixture> previous,
        IReadOnlyDictionary<int, FixtureStats> stats, ForecastOptions opt)
    {
        if (match.HomeTeamId is not { } homeId || match.AwayTeamId is not { } awayId)
            return null;

        var halfLife = Math.Max(1, opt.GoalBaselineHalfLifeDays);
        var played = Before(previous.Concat(current), match.Kickoff)
            .Select(f => new Played(f.FixtureId, Math.Pow(0.5, (match.Kickoff - f.Kickoff).TotalDays / halfLife), f.HomeTeamId!.Value, f.AwayTeamId!.Value,
                f.HomeGoals!.Value, f.AwayGoals!.Value, f.FirstHalfHome + f.FirstHalfAway,
                match.Referee is { } referee && f.Referee is { } other && RefereeRecordBuilder.SameReferee(referee, other)))
            .ToList();
        bool Has(int id) => played.Any(p => p.Home == id || p.Away == id);
        if (played.Count < Math.Max(1, opt.GoalBaselineMinLeagueMatches) || !Has(homeId) || !Has(awayId))
            return null;

        var weight = played.Sum(p => p.Weight);
        var leagueHome = played.Sum(p => p.Weight * p.HomeGoals) / weight;
        var leagueAway = played.Sum(p => p.Weight * p.AwayGoals) / weight;
        if (leagueHome <= 0 || leagueAway <= 0)
            return null;

        var xgWeight = Math.Clamp(opt.GoalBaselineXgWeight, 0, 1);
        var shrink = Math.Max(0, opt.GoalBaselineShrinkMatches);
        (double Attack, double Defence) Rates(int team)
        {
            double scored = 0, conceded = 0, expectedScored = 0, expectedConceded = 0, sum = 0;
            foreach (var p in played.Where(p => p.Home == team || p.Away == team))
            {
                double home = p.HomeGoals, away = p.AwayGoals;
                if (stats.GetValueOrDefault(p.Id) is { HomeXg: { } homeXg, AwayXg: { } awayXg })
                    (home, away) = ((1 - xgWeight) * home + xgWeight * homeXg, (1 - xgWeight) * away + xgWeight * awayXg);

                var isHome = p.Home == team;
                scored += p.Weight * (isHome ? home : away);
                conceded += p.Weight * (isHome ? away : home);
                expectedScored += p.Weight * (isHome ? leagueHome : leagueAway);
                expectedConceded += p.Weight * (isHome ? leagueAway : leagueHome);
                sum += p.Weight;
            }
            var share = sum / (sum + shrink);

            return (1 + (scored / expectedScored - 1) * share, 1 + (conceded / expectedConceded - 1) * share);
        }

        var (homeRates, awayRates) = (Rates(homeId), Rates(awayId));
        var ratings = Elo(current, previous, match.Kickoff);
        var (homeElo, awayElo) = (ratings.GetValueOrDefault(homeId, StartRating), ratings.GetValueOrDefault(awayId, StartRating));
        var factor = Math.Pow(10, (homeElo - awayElo) / GoalScale);
        var eloWeight = Math.Clamp(opt.GoalBaselineEloWeight, 0, 1);
        double Mix(double rate, double elo) => Math.Round(Math.Pow(Math.Max(rate, 0.1), 1 - eloWeight) * Math.Pow(elo, eloWeight), 2);

        int? Yellow(Played p) => stats.GetValueOrDefault(p.Id)?.YellowCards;
        var refereeKnown = played.Any(p => p.SameReferee && Yellow(p) is not null);
        var yellowCards = Total(played, homeId, awayId, Yellow, opt, refereeKnown);

        return new GoalBaseline(
            Mix(leagueHome * homeRates.Attack * awayRates.Defence, leagueHome * factor),
            Mix(leagueAway * awayRates.Attack * homeRates.Defence, leagueAway / factor),
            Math.Round(leagueHome, 2), Math.Round(leagueAway, 2), played.Count)
        {
            Source = GoalBaselineSource.Season,
            HomeElo = (int)Math.Round(homeElo),
            AwayElo = (int)Math.Round(awayElo),
            UsesXg = xgWeight > 0 && played.Any(p => stats.GetValueOrDefault(p.Id) is { HomeXg: not null, AwayXg: not null }),
            FirstHalf = Total(played, homeId, awayId, p => p.FirstHalf, opt),
            Corners = Total(played, homeId, awayId, p => stats.GetValueOrDefault(p.Id)?.Corners, opt),
            YellowCards = yellowCards,
            Adjustments = refereeKnown && yellowCards is not null ? [GoalBaseline.RefereeIncluded] : []
        };
    }

    /// <summary>
    /// Farklı liglerden (ya da kupada karşılaşan) iki takım için yalnızca Elo'dan gol beklentisi.
    /// </summary>
    /// <param name="homeElo">Ev sahibinin lig farkı eklenmiş Elo'su.</param>
    /// <param name="awayElo">Deplasman takımının lig farkı eklenmiş Elo'su.</param>
    /// <returns>Beklenti.</returns>
    public static GoalBaseline ForCup(double homeElo, double awayElo)
    {
        var factor = Math.Pow(10, (homeElo - awayElo) / GoalScale);

        return new GoalBaseline(Math.Round(CupHomeGoals * factor, 2), Math.Round(CupAwayGoals / factor, 2), CupHomeGoals, CupAwayGoals, 0)
        {
            Source = GoalBaselineSource.Cup,
            HomeElo = (int)Math.Round(homeElo),
            AwayElo = (int)Math.Round(awayElo)
        };
    }

    /// <summary>
    /// Takımların maç anındaki Elo puanı (ligin ortalaması yaklaşık 1500).
    /// </summary>
    /// <param name="current">Ligin bu sezon bitmiş maçları.</param>
    /// <param name="previous">Ligin önceki sezon bitmiş maçları; yoksa boş.</param>
    /// <param name="before">Bu andan önceki maçlar sayılır.</param>
    /// <returns>Takım numarasına göre puan.</returns>
    public static Dictionary<int, double> Elo(IReadOnlyList<RefereeFixture> current, IReadOnlyList<RefereeFixture> previous, DateTimeOffset before)
    {
        var ratings = new Dictionary<int, double>();
        var earlier = Before(previous, before).ToList();
        Play(earlier, StartRating);
        if (earlier.Count > 0)
        {
            foreach (var id in ratings.Keys.ToList())
                ratings[id] = StartRating + (ratings[id] - StartRating) * (1 - SeasonRegression);
        }

        Play(Before(current, before), earlier.Count > 0 ? PromotedRating : StartRating);

        return ratings;

        void Play(IEnumerable<RefereeFixture> fixtures, double start)
        {
            foreach (var f in fixtures)
            {
                var (home, away) = (ratings.GetValueOrDefault(f.HomeTeamId!.Value, start), ratings.GetValueOrDefault(f.AwayTeamId!.Value, start));
                var difference = f.HomeGoals!.Value - f.AwayGoals!.Value;
                var expected = 1 / (1 + Math.Pow(10, -(home + HomeAdvantage - away) / 400));
                var actual = difference > 0 ? 1 : difference == 0 ? 0.5 : 0;
                // Farklı galibiyet daha çok puan taşır (World Football Elo ölçeği).
                var margin = Math.Abs(difference) switch { < 2 => 1, 2 => 1.5, var d => (11 + d) / 8.0 };
                var change = KFactor * margin * (actual - expected);
                ratings[f.HomeTeamId!.Value] = home + change;
                ratings[f.AwayTeamId!.Value] = away - change;
            }
        }
    }

    // Başlama anından önce bitmiş, takımları ve skoru bilinen maçlar; eskiden yeniye.
    private static IEnumerable<RefereeFixture> Before(IEnumerable<RefereeFixture> fixtures, DateTimeOffset kickoff) =>
        fixtures.Where(f => f.Kickoff < kickoff - SameMatch && f is { HomeTeamId: not null, AwayTeamId: not null, HomeGoals: not null, AwayGoals: not null })
            .OrderBy(f => f.Kickoff);

    // Maçtaki toplam (korner, sarı kart, ilk yarı golü): lig ortalaması × iki takımın maçlarındaki sapma. Takım etkisi zayıf olduğu için güçlü biçimde ortalamaya çekilir (StatsShrinkMatches).
    // Sarı kartta hakemin yönettiği maçların sapması da aynı yolla çarpılır (withReferee).
    private static double? Total(IReadOnlyList<Played> played, int homeId, int awayId, Func<Played, int?> value, ForecastOptions opt,
        bool withReferee = false)
    {
        var known = played.Select(p => (Match: p, Value: value(p))).Where(x => x.Value is not null).Select(x => (x.Match, Value: (double)x.Value!.Value)).ToList();
        if (known.Count < Math.Max(1, opt.GoalBaselineMinLeagueMatches))
            return null;

        var average = known.Sum(x => x.Match.Weight * x.Value) / known.Sum(x => x.Match.Weight);
        if (average <= 0)
            return null;

        double Ratio(Func<Played, bool> counts)
        {
            var own = known.Where(x => counts(x.Match)).ToList();
            var weight = own.Sum(x => x.Match.Weight);

            return weight <= 0 ? 1 : 1 + (own.Sum(x => x.Match.Weight * x.Value) / weight / average - 1) * weight / (weight + Math.Max(0, opt.StatsShrinkMatches));
        }

        return Math.Round(average * Ratio(p => p.Home == homeId || p.Away == homeId) * Ratio(p => p.Home == awayId || p.Away == awayId)
            * (withReferee ? Ratio(p => p.SameReferee) : 1), 2);
    }
}

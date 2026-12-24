using MatchForecast.Api.Options;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Veriye dayalı beklenti, modelden bağımsız. Kaynaklar, sırayla:
 * 1. SeasonRatings.ForLeague: ligin bu ve önceki sezon maçları (son maçlar ağır, xG ve Elo dahil); korner, sarı kart ve ilk yarı golü de verir.
 * 2. SeasonRatings.ForCup: kupa ve Avrupa maçında takımların Elo'su ve lig farkı. Takımlar aynı üst ligdeyse ve ligin xG'si varsa 1. kaynak kullanılır (SeasonRatingsLoader).
 * 3. From: puan durumundaki iç saha / deplasman gol ortalamaları (API-Football standings "home" / "away"); ilk ikisi alınamazsa kullanılır.
 * Puan durumundan hesap (From):
 * - Lig ortalaması: tüm takımların iç saha maçlarında atılan gol / iç saha maçı (LH) ve deplasman maçlarında atılan gol / deplasman maçı (LA).
 * - Ev λ = LH × (ev sahibinin iç sahada attığı gol oranı / LH) × (deplasman takımının deplasmanda yediği gol oranı / LH); deplasman λ aynı şekilde LA ile.
 * - Az maçlı takımın oranı lig ortalamasına (1) doğru çekilir: ağırlık = maç / (maç + GoalBaselineShrinkMatches). Sezon başında 2 maçla 3 gol atan takım "1,5 gol" sayılmaz.
 * - Puan durumu yoksa (kupa, eleme) ya da ligde yeterli iç saha maçı yoksa (GoalBaselineMinLeagueMatches) null: model tek başına çalışır.
 * Model bu değeri prompt'ta görür (ForecastPrompt) ve en fazla GoalBaselineMaxDeviation sapabilir (Anchor): eksik oyuncu, ilk 11, hoca değişikliği gibi bu verinin bilmediği nedenler için pay kalır, ama aynı maça iki çağrıda çok farklı gol beklentisi gelmez.
 */
public sealed record GoalBaseline(double Home, double Away, double LeagueHome, double LeagueAway, int LeagueMatches)
{
    // Sarı kart beklentisine hakemin ortalaması katıldıysa Adjustments'a yazılan not (SeasonRatings).
    public const string RefereeIncluded = "sarı kartta hakemin ortalaması dahil";

    // Hesabın kaynağı (GoalBaselineSource); prompt metni ve kupa sapma payı buna göre seçilir.
    public string Source { get; init; } = GoalBaselineSource.Standings;

    // Takımların Elo puanı; puan durumundan hesapta null.
    public int? HomeElo { get; init; }
    public int? AwayElo { get; init; }

    // Hesapta en az bir maçın xG'si kullanıldıysa true.
    public bool UsesXg { get; init; }

    // Maçtaki toplam ilk yarı golü, korner ve sarı kart beklentisi (iki takım); hesaplanamadıysa null.
    public double? FirstHalf { get; init; }
    public double? Corners { get; init; }
    public double? YellowCards { get; init; }

    // Kesin eksiklerin ya da resmi 11'in payı hesaba katıldıysa true (WithAbsences).
    public bool AbsencesApplied { get; init; }

    // Uygulanan diğer düzeltmeler (tarafsız saha, seyircisiz maç, aradaki maçlar, derbi, hakem, rövanş); prompt'ta beklentinin yanına yazılır.
    public IReadOnlyList<string> Adjustments { get; init; } = [];

    /// <summary>
    /// Eksik oyuncuların ve resmi 11'in etkisini gol beklentisine yansıtır (AbsenceImpact, LineupStrength); ilk yarı beklentisi aynı oranda değişir.
    /// </summary>
    /// <param name="homeFactor">Ev sahibinin çarpanı.</param>
    /// <param name="awayFactor">Deplasman takımının çarpanı.</param>
    /// <returns>Düzeltilmiş beklenti; iki çarpan da 1 ise aynı nesne.</returns>
    public GoalBaseline WithAbsences(double homeFactor, double awayFactor)
    {
        if (homeFactor == 1 && awayFactor == 1)
            return this;

        return Scale(homeFactor, awayFactor) with { AbsencesApplied = true };
    }

    /// <summary>
    /// Ev sahibi avantajını azaltır ya da kaldırır (tarafsız saha, seyircisiz maç; VenueEffect). Toplam gol yaklaşık aynı kalır.
    /// </summary>
    /// <param name="share">Avantajın kalan payı; 0 = tarafsız saha.</param>
    /// <param name="reason">Prompt'a yazılacak neden.</param>
    /// <returns>Düzeltilmiş beklenti.</returns>
    public GoalBaseline WithHomeAdvantage(double share, string reason)
    {
        if (share >= 1 || LeagueHome <= 0 || LeagueAway <= 0)
            return this;

        var factor = Math.Pow(LeagueHome / LeagueAway, -(1 - Math.Max(share, 0)) / 2);

        return Scale(factor, 1 / factor) with { Adjustments = [.. Adjustments, reason] };
    }

    /// <summary>
    /// Aradaki maçların etkisi (HeadToHead.Factor): ev sahibininki çarpılır, deplasmanınki bölünür. Yalnızca lig maçı verisinden hesapta ölçüldü, diğerlerinde uygulanmaz.
    /// </summary>
    /// <param name="factor">Ev sahibinin çarpanı.</param>
    /// <returns>Düzeltilmiş beklenti.</returns>
    public GoalBaseline WithHeadToHead(double factor) =>
        Source != GoalBaselineSource.Season || factor == 1 || factor <= 0
            ? this
            : Scale(factor, 1 / factor) with { Adjustments = [.. Adjustments, "aradaki maçlar dahil"] };

    /// <summary>
    /// Büyük rekabette (Derbies) sarı kart beklentisini artırır.
    /// </summary>
    /// <param name="cardFactor">Artış oranı (0,25 = %25).</param>
    /// <returns>Düzeltilmiş beklenti; sarı kart beklentisi yoksa aynı nesne.</returns>
    public GoalBaseline WithDerby(double cardFactor) =>
        YellowCards is { } cards && cardFactor > 0
            ? this with { YellowCards = Math.Round(cards * (1 + cardFactor), 2), Adjustments = [.. Adjustments, "derbi: sarı kart beklentisi artırıldı"] }
            : this;

    /// <summary>
    /// UEFA rövanşında ilk maçta geride kalan takımın gol beklentisini artırır (SecondLeg.Factors).
    /// </summary>
    /// <param name="homeFactor">Ev sahibinin çarpanı.</param>
    /// <param name="awayFactor">Deplasman takımının çarpanı.</param>
    /// <returns>Düzeltilmiş beklenti; iki çarpan da 1 ise aynı nesne.</returns>
    public GoalBaseline WithSecondLeg(double homeFactor, double awayFactor) =>
        homeFactor == 1 && awayFactor == 1
            ? this
            : Scale(homeFactor, awayFactor) with { Adjustments = [.. Adjustments, "rövanş: ilk maçın skoru dahil"] };

    /// <summary>
    /// Şampiyonluğu garantilemiş takımın rakibinin gol beklentisini artırır (SeasonStakes.ConcedeFactor).
    /// </summary>
    /// <param name="homeFactor">Ev sahibinin çarpanı (deplasman takımı şampiyon olduysa 1'den büyük).</param>
    /// <param name="awayFactor">Deplasman takımının çarpanı.</param>
    /// <returns>Düzeltilmiş beklenti; iki çarpan da 1 ise aynı nesne.</returns>
    public GoalBaseline WithChampion(double homeFactor, double awayFactor) =>
        homeFactor == 1 && awayFactor == 1
            ? this
            : Scale(homeFactor, awayFactor) with { Adjustments = [.. Adjustments, "şampiyonluğu garantileyen takım: rakibin gol beklentisi artırıldı"] };

    // Gol beklentilerini çarpar; ilk yarı beklentisi toplamla aynı oranda değişir.
    private GoalBaseline Scale(double homeFactor, double awayFactor)
    {
        var (home, away) = (Home * homeFactor, Away * awayFactor);

        return this with
        {
            Home = Math.Round(home, 2),
            Away = Math.Round(away, 2),
            FirstHalf = FirstHalf is { } fh && Home + Away > 0 ? Math.Round(fh * (home + away) / (Home + Away), 2) : FirstHalf
        };
    }

    /// <summary>
    /// Puan durumundan gol beklentisini hesaplar.
    /// </summary>
    /// <param name="standings">Maçın liginin puan durumu</param>
    /// <param name="match">Maç</param>
    /// <param name="opt">Tahmin ayarları</param>
    /// <returns>Beklenti; hesaplanamazsa null</returns>
    public static GoalBaseline? From(LeagueStandings? standings, MatchSummary match, ForecastOptions opt)
    {
        if (standings is null || standings.Rows.Count == 0)
            return null;

        var homeRow = Find(standings, match.HomeTeamId, match.HomeTeam);
        var awayRow = Find(standings, match.AwayTeamId, match.AwayTeam);
        if (homeRow?.Home is not { } home || awayRow?.Away is not { } away)
            return null;

        var homeRecords = standings.Rows.Select(r => r.Home).OfType<VenueRecord>().ToList();
        var awayRecords = standings.Rows.Select(r => r.Away).OfType<VenueRecord>().ToList();
        var leagueMatches = homeRecords.Sum(r => r.Played);
        var awayMatches = awayRecords.Sum(r => r.Played);
        if (leagueMatches < Math.Max(1, opt.GoalBaselineMinLeagueMatches) || awayMatches == 0)
            return null;

        var leagueHome = homeRecords.Sum(r => r.GoalsFor) / (double)leagueMatches;
        var leagueAway = awayRecords.Sum(r => r.GoalsFor) / (double)awayMatches;
        if (leagueHome <= 0 || leagueAway <= 0)
            return null;

        var k = Math.Max(0, opt.GoalBaselineShrinkMatches);
        double Ratio(int goals, int played, double average) =>
            played == 0 ? 1 : 1 + (goals / (double)played / average - 1) * played / (played + k);

        var homeLambda = leagueHome * Ratio(home.GoalsFor, home.Played, leagueHome) * Ratio(away.GoalsAgainst, away.Played, leagueHome);
        var awayLambda = leagueAway * Ratio(away.GoalsFor, away.Played, leagueAway) * Ratio(home.GoalsAgainst, home.Played, leagueAway);

        return new GoalBaseline(Math.Round(homeLambda, 2), Math.Round(awayLambda, 2), Math.Round(leagueHome, 2), Math.Round(leagueAway, 2), leagueMatches);
    }

    /// <summary>
    /// Modelin ev / deplasman gol beklentisini bu değerin ±maxDeviation aralığına çeker.
    /// İlk yarı beklentisi aynı oranda ölçeklenir; model değer vermediyse bu değer kullanılır.
    /// İlk yarı golü, korner ve sarı kart beklentisi varsa modelin değeri onların ±statsDeviation aralığına çekilir.
    /// </summary>
    /// <param name="ai">Modelin cevabı</param>
    /// <param name="maxDeviation">En fazla sapma oranı (0,2 = %20)</param>
    /// <param name="statsDeviation">İlk yarı golü, korner ve sarı kart için en fazla sapma oranı</param>
    /// <returns>Düzeltilmiş cevap</returns>
    public AiStatsResponse Anchor(AiStatsResponse ai, double maxDeviation, double statsDeviation = 1)
    {
        var d = Math.Clamp(maxDeviation, 0, 1);
        double Clamp(double? value, double baseline) => Math.Round(Math.Clamp(value ?? baseline, baseline * (1 - d), baseline * (1 + d)), 2);

        var home = Clamp(ai.HomeGoals?.Expected, Home);
        var away = Clamp(ai.AwayGoals?.Expected, Away);
        var reason = LocalizedText.Of("Takımların sezon verisinden hesaplandı.", "Calculated from the teams' season data.");
        AiMetric Metric(AiMetric? original, double value) =>
            original is null ? new AiMetric(value, reason.Tr, reason.En) : original with { Expected = value };

        var firstHalf = ai.FirstHalfGoals;
        if (firstHalf?.Expected is { } fh && ai.HomeGoals?.Expected is { } aiHome && ai.AwayGoals?.Expected is { } aiAway && aiHome + aiAway > 0)
            firstHalf = firstHalf with { Expected = Math.Round(fh * (home + away) / (aiHome + aiAway), 2) };

        var s = Math.Clamp(statsDeviation, 0, 1);
        // Modelin vermediği metrik eklenmez; yalnızca verdiği değer sınırlanır.
        AiMetric? Limit(AiMetric? original, double? baseline) =>
            original?.Expected is { } value && baseline is { } b
                ? original with { Expected = Math.Round(Math.Clamp(value, b * (1 - s), b * (1 + s)), 2) }
                : original;

        return ai with
        {
            HomeGoals = Metric(ai.HomeGoals, home),
            AwayGoals = Metric(ai.AwayGoals, away),
            FirstHalfGoals = Limit(firstHalf, Home + Away > 0 ? FirstHalf * (home + away) / (Home + Away) : FirstHalf),
            Corners = Limit(ai.Corners, Corners),
            YellowCards = Limit(ai.YellowCards, YellowCards)
        };
    }

    private static StandingRow? Find(LeagueStandings standings, int? teamId, string team) =>
        standings.Rows.FirstOrDefault(r => teamId is not null && r.TeamId == teamId)
        ?? standings.Rows.FirstOrDefault(r => string.Equals(r.Team, team, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// GoalBaseline.Source değerleri.
/// </summary>
public static class GoalBaselineSource
{
    public const string Season = "season";
    public const string Cup = "cup";
    public const string Standings = "standings";
}

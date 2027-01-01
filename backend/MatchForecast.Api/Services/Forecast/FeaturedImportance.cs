using MatchForecast.Api.Services.Matches;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Ana sayfadaki "Günün öne çıkan maçları" için sıralama puanı (büyük olan önce). Ek API / AI çağrısı yapmaz.
 * - Küresel ilgi (AbsenceReport.GlobalInterest, 0-100): tahmin araştırmasında Gemini'nin maça verdiği puan (derbi, final, zirve yarışı, kulüplerin küresel taraftar kitlesi). Puanı olan maç 100 + ilgi alır; puanı olmayan maçların önünde durur.
 * - Puan yoksa (araştırma kapalı / başarısız ya da alan gelmedi) yalnızca lig: PopularLeagues sırasına göre 30 - 2 × sıra (Süper Lig 30, Eredivisie 28, Şampiyonlar Ligi 22, Premier League 20, ...); popüler olmayan lig 0.
 * Örnek: Tottenham – Arsenal (ilgi 85) 185, Erzurumspor – Kocaelispor (ilgi 15) 115, araştırılmamış bir Premier League maçı 20.
 */
public static class FeaturedImportance
{
    public const int ResearchedBase = 100;

    public static int Score(MatchSummary match, int? globalInterest) =>
        globalInterest is { } interest
            ? ResearchedBase + Math.Clamp(interest, 0, 100)
            : PopularLeagues.Rank(match) is { } rank ? Math.Max(0, 30 - 2 * rank) : 0;

    /// <summary>
    /// Kayıtlı tahminden ana sayfa / maç listesi özeti.
    /// </summary>
    /// <param name="fixtureId">Maç numarası</param>
    /// <param name="forecast">Kayıtlı tahmin</param>
    /// <returns>Özet; Popular okunurken işaretlendiği için burada false</returns>
    public static FeaturedOutcome Outcome(int fixtureId, ForecastResult forecast)
    {
        var o = forecast.Outcomes;
        var top = forecast.Predictions?.FirstOrDefault();
        // Maç sayfasındaki muhtemel skorla aynı: en olası sonuçla uyumlu olan.
        var score = ForecastChange.FullTime(o).Score;

        return new FeaturedOutcome(fixtureId, o.Home, o.Draw, o.Away, BroadcastPages.WithDefault(forecast.Match, forecast.Absences?.Broadcast),
            Score(forecast.Match, forecast.Absences?.GlobalInterest),
            WithLineups: !forecast.LineupsAfterForecast && forecast.Lineups?.Any(l => l.Kind == TeamLineup.Official) == true,
            TopPick: top is null ? null : new FeaturedPick(top.Label, top.Confidence),
            LikelyScore: score is null ? null : $"{score.Home}-{score.Away}");
    }
}
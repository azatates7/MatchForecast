using MatchForecast.Models.Common;

namespace MatchForecast.Models.Response;

/// <summary>
/// İkinci yarı analizi: devre arasında BİR KEZ üretilir, sonra değiştirilmez (ForecastResult.SecondHalf).
/// </summary>
/// <remarks>
/// Gemini ilk yarı verisinden (skor, olaylar, istatistikler, maç öncesi tahmin) ikinci yarının gol, korner ve sarı kart beklentisini verir; olasılıklar skor modelinde (Dixon-Coles) hesaplanır.
/// Yüzdeler 0-100 tam sayı.
/// </remarks>
/// <param name="GeneratedAt">Üretildiği an (ekranda "son güncelleme").</param>
/// <param name="HalftimeHome">Üretildiği andaki ilk yarı skoru (ev sahibi).</param>
/// <param name="HalftimeAway">Üretildiği andaki ilk yarı skoru (deplasman).</param>
/// <param name="ExpectedHomeGoals">İkinci yarıda ev sahibinin beklenen golü.</param>
/// <param name="ExpectedAwayGoals">İkinci yarıda deplasmanın beklenen golü.</param>
/// <param name="GoalYes">İkinci yarıda en az bir gol olma olasılığı.</param>
/// <param name="Over15">İkinci yarıda 2 veya daha fazla gol olasılığı.</param>
/// <param name="FinalHome">Maç sonu (ilk yarı skoru + ikinci yarı) ev sahibi kazanır.</param>
/// <param name="FinalDraw">Maç sonu beraberlik.</param>
/// <param name="FinalAway">Maç sonu deplasman kazanır.</param>
/// <param name="BothTeamsScore">Maç sonunda iki takımın da gol atmış olması.</param>
/// <param name="LikelyFinalScores">En olası 3 maç sonu skoru.</param>
/// <param name="NextGoalHome">Sonraki golü ev sahibi atar.</param>
/// <param name="NextGoalAway">Sonraki golü deplasman atar.</param>
/// <param name="NoMoreGoals">Maçta başka gol olmaz.</param>
/// <param name="ExpectedCorners">İkinci yarıda beklenen korner.</param>
/// <param name="CornersLine">İkinci yarı korner çizgisi (beklentiye en yakın x.5).</param>
/// <param name="CornersOver">Korner çizgisinin üstü olasılığı.</param>
/// <param name="ExpectedYellowCards">İkinci yarıda beklenen sarı kart.</param>
/// <param name="YellowCardsLine">İkinci yarı sarı kart çizgisi (beklentiye en yakın x.5).</param>
/// <param name="YellowCardsOver">Sarı kart çizgisinin üstü olasılığı.</param>
/// <param name="Summary">İkinci yarı beklentisinin kısa özeti, Türkçe ve İngilizce.</param>
/// <param name="FirstHalf">Analizde kullanılan ilk yarı istatistikleri; alınamadıysa null.</param>
public sealed record SecondHalfForecast(
    DateTimeOffset GeneratedAt,
    int HalftimeHome,
    int HalftimeAway,
    double ExpectedHomeGoals,
    double ExpectedAwayGoals,
    int GoalYes,
    int Over15,
    int FinalHome,
    int FinalDraw,
    int FinalAway,
    int BothTeamsScore,
    IReadOnlyList<ScoreChance> LikelyFinalScores,
    int NextGoalHome,
    int NextGoalAway,
    int NoMoreGoals,
    double ExpectedCorners,
    decimal CornersLine,
    int CornersOver,
    double ExpectedYellowCards,
    decimal YellowCardsLine,
    int YellowCardsOver,
    LocalizedText Summary,
    MatchStatistics? FirstHalf);
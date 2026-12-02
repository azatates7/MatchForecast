using MatchForecast.Models.Common;

namespace MatchForecast.Models.Response;

/*
 * İkinci yarı analizi: devre arasında BİR KEZ üretilir, sonra değiştirilmez (ForecastResult.SecondHalf).
 * Gemini ilk yarı verisinden (skor, olaylar, istatistikler, maç öncesi tahmin) ikinci yarının gol, korner ve sarı kart
 * beklentisini verir; olasılıklar skor modelinde (Dixon-Coles) hesaplanır. Yüzdeler 0-100 tam sayı.
 */
/// <param name="GeneratedAt">Üretildiği an (ekranda "son güncelleme").</param>
/// <param name="HalftimeHome">Üretildiği andaki ilk yarı skoru.</param>
/// <param name="ExpectedHomeGoals">İkinci yarıda ev sahibinin beklenen golü.</param>
/// <param name="GoalYes">İkinci yarıda en az bir gol olma olasılığı.</param>
/// <param name="Over15">İkinci yarıda 2 veya daha fazla gol olasılığı.</param>
/// <param name="FinalHome">Maç sonu (ilk yarı skoru + ikinci yarı) ev sahibi kazanır.</param>
/// <param name="BothTeamsScore">Maç sonunda iki takımın da gol atmış olması.</param>
/// <param name="LikelyFinalScores">En olası 3 maç sonu skoru.</param>
/// <param name="NextGoalHome">Sonraki golü ev sahibi atar; NoMoreGoals: maçta başka gol olmaz.</param>
/// <param name="CornersLine">İkinci yarı korner çizgisi (beklentiye en yakın x.5); CornersOver bu çizginin üstü.</param>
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
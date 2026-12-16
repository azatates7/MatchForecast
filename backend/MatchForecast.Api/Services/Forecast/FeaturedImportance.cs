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
}
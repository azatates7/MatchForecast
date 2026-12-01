namespace MatchForecast.Models.Response;

/*
 * Maç olayı (API-Football /fixtures/events). Zaman sırasıyla listelenir; penaltı atışları dahil edilmez.
 * - Side: "home" | "away" (olayın takımı).
 * - Type: MatchEventTypes sabitlerinden biri.
 * - Player / PlayerId: golü atan, kartı gören, VAR kararının oyuncusu; oyuncu değişikliğinde GİREN oyuncu.
 * - Related / RelatedId: golde asist yapan; oyuncu değişikliğinde ÇIKAN oyuncu.
 * - Detail: kartta API'nin gerekçesi ("Foul", "Argument"), VAR'da kararı ("Goal cancelled"); ekranda çevrilir.
 * - Score: gol olaylarında o golden sonraki skor ("ev-dep", ör. "2-1"); diğerlerinde null.
 */
public sealed record MatchEvent(
    int Minute,
    int? Extra,
    string Side,
    string Type,
    string? Player,
    int? PlayerId,
    string? Related = null,
    int? RelatedId = null,
    string? Detail = null,
    string? Score = null);

public static class MatchEventTypes
{
    public const string Goal = "Goal";
    public const string OwnGoal = "OwnGoal";
    public const string PenaltyGoal = "PenaltyGoal";
    public const string MissedPenalty = "MissedPenalty";
    public const string YellowCard = "YellowCard";
    public const string RedCard = "RedCard";
    public const string SecondYellow = "SecondYellow";
    public const string Substitution = "Substitution";
    public const string Var = "Var";
}
namespace MatchForecast.Models.Response;

/*
 * Maç sonucu olasılıkları (yüzde). Home + Draw + Away her zaman 100'dür.
 * İlk yarı alanları, model ilk yarı gol beklentisi vermediyse null olur.
 * PenaltyYes: maçta en az bir penaltı verilme olasılığı; model penaltı beklentisi vermediyse veya eski kayıtsa null.
 * LikelyScores / LikelyFirstHalfScores: skor tablosundan (Dixon-Coles) en olası 3 maç sonu ve ilk yarı skoru, olasılığa göre azalan. İlk yarı beklentisi yoksa veya eski kayıtsa null.
 * QualifyHome / QualifyAway: turu belirleyen kupa maçında turu geçme (finalde kupayı kazanma) olasılığı, uzatma ve penaltılar dahil (Qualification); diğer maçlarda null.
 */
public sealed record OutcomeProbabilities(
    int Home,
    int Draw,
    int Away,
    int BttsYes,
    int? FirstHalfHome,
    int? FirstHalfDraw,
    int? FirstHalfAway,
    int? PenaltyYes = null,
    IReadOnlyList<ScoreChance>? LikelyScores = null,
    IReadOnlyList<ScoreChance>? LikelyFirstHalfScores = null,
    int? QualifyHome = null,
    int? QualifyAway = null);
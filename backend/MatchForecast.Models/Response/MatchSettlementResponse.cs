using MatchForecast.Models.Common;

namespace MatchForecast.Models.Response;

/*
 * GET /api/matches/{id}/settlement: bitmiş maçta kayıtlı tahminin sonucu ("Tahmin nasıl sonuçlandı ?").
 * - Skorlar normal süre skorudur (isabet raporuyla aynı kural); ilk yarı skoru yoksa null.
 * - Picks: tahmindeki "En olası N tahmin" listesi, sırasıyla. Hit null: karar verilemedi (ör. sarı kart istatistiği henüz
 *   toplanmadı ya da ligde yok, ilk yarı skoru yok); Settled bunları saymaz.
 * - BeforeKickoff false: tahmin maç başladıktan sonra yenilenmiş; isabet raporuna girmez, ekranda not düşülür.
 * - WithLineups: tahmin resmi 11'lerle üretildi (maç öncesi yenileme).
 * - ExpectedHome / ExpectedAway: modelin gol beklentisi (λ), gerçekleşen skorla yan yana gösterilir.
 * - FirstHalf / FullTime: tahminin beklediği ilk yarı ve maç sonucu (1-X-2'nin en olasısı, öne çıkan tahmin kartındakiyle
 *   aynı kural) ve tutup tutmadığı. İlk yarı olasılığı olmayan eski kayıtta FirstHalf null; ilk yarı skoru yoksa Hit null.
 *   Halkadaki sayıma girmez (o yalnızca "En olası N tahmin" listesidir).
 */
public sealed record MatchSettlementResponse(
    int FixtureId,
    int HomeGoals,
    int AwayGoals,
    int? HalfTimeHomeGoals,
    int? HalfTimeAwayGoals,
    DateTimeOffset GeneratedAt,
    bool BeforeKickoff,
    bool WithLineups,
    decimal? ExpectedHome,
    decimal? ExpectedAway,
    IReadOnlyList<SettledPick> Picks,
    int Hits,
    int Settled,
    SettledOutcome? FirstHalf = null,
    SettledOutcome? FullTime = null);

// Outcome: "home" / "draw" / "away"; Probability: tahmindeki olasılık (%); Score: beklenen skor ("2-1"), sonuçla uyumlu en olası skor.
public sealed record SettledOutcome(string Outcome, int Probability, bool? Hit, string? Score = null);

public sealed record SettledPick(int Rank, LocalizedText Label, string Market, string Selection, int Confidence, bool? Hit);
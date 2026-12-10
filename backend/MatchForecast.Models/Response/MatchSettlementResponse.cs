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
    int Settled);

public sealed record SettledPick(int Rank, LocalizedText Label, string Market, string Selection, int Confidence, bool? Hit);
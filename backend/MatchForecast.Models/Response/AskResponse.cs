namespace MatchForecast.Models.Response;

/// <summary>
/// Yapay zekaya sorulan sorunun cevabı ve dayandığı kayıtlar.
/// </summary>
/// <param name="Answer">Cevap, istek dilinde düz metin.</param>
/// <param name="Sources">Cevabın dayandığı maçlar; kayıt bulunamadıysa boş.</param>
public sealed record AskResponse(string Answer, IReadOnlyList<AskSource> Sources);

/// <summary>
/// Cevapta kullanılan maç kaydı.
/// </summary>
/// <param name="Kind">"cache": hazır tahmin (Redis), "database": kayıtlı tahmin, "similar": sorulan maçın kaydı yok, takımların geçmiş maçı, "fixture": yalnızca maç bilgisi (tahmini yok).</param>
/// <param name="FixtureId">Maç numarası.</param>
/// <param name="Match">"Ev sahibi – Deplasman".</param>
public sealed record AskSource(string Kind, int FixtureId, string Match)
{
    public const string Cache = "cache";
    public const string Database = "database";
    public const string Similar = "similar";
    public const string Fixture = "fixture";
}

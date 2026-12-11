namespace MatchForecast.Models.Response;

/// <summary>
/// Takımın bu maçtan sonraki ilk resmi maçı (API-Football fixtures?team=&amp;next=); maçın önceliği için.
/// </summary>
/// <remarks>
/// Birkaç gün sonra daha önemli bir maçı (lig zirvesi, derbi, kupa) olan takım bu maçta rotasyon yapabilir.
/// Prompt "sonraki maç" satırına, ekran Maç bağlamı tablosuna yazar.
/// </remarks>
/// <param name="Kickoff">Maçın başlama zamanı.</param>
/// <param name="Competition">Turnuva adı.</param>
/// <param name="FixtureId">Maçın API-Football numarası.</param>
/// <param name="Opponent">Rakip takımın adı; bilinmiyorsa null.</param>
/// <param name="IsHome">Takım ev sahibiyse true; bilinmiyorsa null.</param>
public sealed record TeamNextMatch(DateTimeOffset Kickoff, string Competition, int FixtureId, string? Opponent = null, bool? IsHome = null);
namespace MatchForecast.Models.Response;

/// <summary>
/// API-Football'un maça özel eksik oyuncu kaydı (/injuries?fixture=): cezalı, sakat ya da şüpheli oyuncu.
/// </summary>
/// <param name="TeamId">Oyuncunun takımının API-Football numarası.</param>
/// <param name="PlayerId">Oyuncunun API-Football numarası; yoksa null.</param>
/// <param name="Player">Oyuncunun adı (API'deki kısaltılmış ad, ör. "D. Saba").</param>
/// <param name="Type">"Missing Fixture" (oynamayacak) veya "Questionable" (şüpheli).</param>
/// <param name="Reason">API'nin İngilizce gerekçesi ("Yellow Cards", "Red Card", "Knee Injury" …); yoksa null.</param>
public sealed record FixtureInjury(int TeamId, int? PlayerId, string Player, string Type, string? Reason)
{
    public const string Missing = "Missing Fixture";
    public const string Questionable = "Questionable";
}
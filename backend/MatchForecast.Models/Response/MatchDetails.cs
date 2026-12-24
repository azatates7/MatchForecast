namespace MatchForecast.Models.Response;

/// <summary>
/// Skor ve olasılığı (yüzde). Muhtemel skor listelerinde kullanılır.
/// </summary>
public sealed record ScoreChance(int Home, int Away, int Percent);

/// <summary>
/// Takımların teknik direktörleri (API-Football /coachs); bulunamayan null.
/// </summary>
public sealed record MatchCoaches(string? Home, string? Away);

/*
 * Bir takımın ilk 11'i.
 * - Kind "Official": API-Football /fixtures/lineups (resmi kadro, maçtan ~20-40 dk önce açıklanır).
 * - Kind "Probable": eksik oyuncu aramasıyla aynı Gemini aramasında basının muhtemel 11'i (ek arama yok). Kesin değildir.
 * Formation: ör. "4-2-3-1"; bilinmiyorsa null. Coach: resmi kadroda açıklanan teknik direktör; muhtemel 11'de null.
 * Substitutes: resmi maç kadrosundaki yedekler (API-Football "substitutes"); muhtemel 11'de ya da API yedek vermediyse null.
 * Resmi kadroda (ilk 11 + yedekler) adı olmayan oyuncu o maçta oynamaz.
 */
public sealed record TeamLineup(string Team, string? Formation, IReadOnlyList<LineupPlayer> Players, string Kind, string? Coach = null,
    IReadOnlyList<LineupPlayer>? Substitutes = null)
{
    public const string Official = "Official";
    public const string Probable = "Probable";
}

/*
 * İlk 11'deki oyuncu. Number / Position / Photo kadrodan (resmi kadroda API'den) gelir; eşleşmeyen oyuncuda null.
 * Position: "Goalkeeper" | "Defender" | "Midfielder" | "Attacker".
 * Rating: takımıyla bu sezonki maç başına ortalama puanı; saklanmaz, okunurken eklenir (LineupRatings).
 */
public sealed record LineupPlayer(string Name, int? Number = null, string? Position = null, int? PlayerId = null, string? Photo = null,
    double? Rating = null);
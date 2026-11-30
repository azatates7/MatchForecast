namespace MatchForecast.Models.Response;

/*
 * Takım kadrosundaki oyuncu (API-Football /players/squads). Eksik oyuncuları kimliğe bağlamak, mevki ve fotoğraf göstermek için kullanılır. Position: "Goalkeeper" | "Defender" | "Midfielder" | "Attacker" (tanınmayan değer null).
 * Photo: yalnızca https adresi kabul edilir; yoksa null.
 */
public sealed record SquadPlayer(int Id, string Name, string? Position, int? Number, string? Photo)
{
    public const string Goalkeeper = "Goalkeeper";
    public const string Defender = "Defender";
    public const string Midfielder = "Midfielder";
    public const string Attacker = "Attacker";

    public static string? NormalizePosition(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "goalkeeper" => Goalkeeper,
        "defender" => Defender,
        "midfielder" => Midfielder,
        "attacker" or "forward" => Attacker,
        _ => null
    };
}
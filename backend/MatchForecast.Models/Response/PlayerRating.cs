namespace MatchForecast.Models.Response;

/*
 * Bitmiş maçta oyuncu puanları (API-Football /fixtures/players, games.rating). Yalnızca puanı olan (oynamış) oyuncular;
 * takım içinde puana göre büyükten küçüğe. Herkese açık (misafir yalnızca bugünün izinli maçlarında).
 */
/// <param name="PlayerId">API-Football oyuncu numarası (Transfermarkt bağlantısı için); yoksa null.</param>
/// <param name="Position">Goalkeeper / Defender / Midfielder / Attacker (API kısaltmasından; kadrodaki mevkiyle aynı); bilinmiyorsa null.</param>
/// <param name="Rating">Maç puanı (ör. 7.4).</param>
public sealed record PlayerRating(
    int? PlayerId,
    string Name,
    string? Photo,
    string? Position,
    int? Number,
    int? Minutes,
    double Rating,
    bool Substitute,
    bool Captain,
    int Goals,
    int Assists);

public sealed record MatchPlayerRatings(IReadOnlyList<PlayerRating> Home, IReadOnlyList<PlayerRating> Away);
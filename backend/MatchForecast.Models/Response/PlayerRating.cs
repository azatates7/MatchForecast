namespace MatchForecast.Models.Response;

/// <summary>
/// Bitmiş maçta bir oyuncunun puanı ve maçtaki bilgileri (API-Football /fixtures/players, games.rating).
/// </summary>
/// <remarks>
/// Yalnızca puanı olan (oynamış) oyuncular döner.
/// Takım içinde sıra: ilk 11 kaleciden hücuma (resmi kadro sırası; yoksa mevkiye göre), ardından oyuna girenler giriş sırasıyla.
/// Herkese açık (misafir yalnızca bugünün izinli maçlarında).
/// </remarks>
/// <param name="PlayerId">API-Football oyuncu numarası (Transfermarkt bağlantısı için); yoksa null.</param>
/// <param name="Name">Oyuncunun adı.</param>
/// <param name="Photo">Oyuncu fotoğrafının adresi; yoksa null.</param>
/// <param name="Position">Goalkeeper / Defender / Midfielder / Attacker (API kısaltmasından; kadrodaki mevkiyle aynı); bilinmiyorsa null.</param>
/// <param name="Number">Forma numarası; yoksa null.</param>
/// <param name="Minutes">Oynadığı dakika; yoksa null.</param>
/// <param name="Rating">Maç puanı (ör. 7.4); oynadığı hâlde puanlanmamışsa (ör. erken oyundan çıkan ilk 11 oyuncusu) null.</param>
/// <param name="Substitute">Yedekten başladı.</param>
/// <param name="Captain">Takım kaptanı.</param>
/// <param name="Goals">Attığı gol.</param>
/// <param name="Assists">Yaptığı asist.</param>
/// <param name="SubbedOff">Oyundan çıktığı dakika; çıkmadıysa null.</param>
/// <param name="SubbedOn">Oyuna girdiği dakika; girmediyse null.</param>
/// <param name="SentOff">Kırmızı kartla atıldı (maç olaylarından).</param>
public sealed record PlayerRating(
    int? PlayerId,
    string Name,
    string? Photo,
    string? Position,
    int? Number,
    int? Minutes,
    double? Rating,
    bool Substitute,
    bool Captain,
    int Goals,
    int Assists,
    int? SubbedOff = null,
    int? SubbedOn = null,
    bool SentOff = false);

// HomeFormation / AwayFormation: resmi kadronun dizilişi (ör. "4-2-3-1"); ilk 11 kadro sırasıyla dizildiyse verilir, yoksa
// null (ekran saha yerine liste gösterir).
public sealed record MatchPlayerRatings(
    IReadOnlyList<PlayerRating> Home,
    IReadOnlyList<PlayerRating> Away,
    string? HomeFormation = null,
    string? AwayFormation = null);
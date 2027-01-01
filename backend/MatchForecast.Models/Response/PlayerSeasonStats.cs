namespace MatchForecast.Models.Response;

/// <summary>
/// Oyuncunun bu sezon takımında tüm turnuvalardaki toplam istatistiği (API-Football players?team=&amp;season=).
/// </summary>
/// <param name="PlayerId">API-Football oyuncu numarası; eksik oyuncu listesiyle (TeamAbsence.PlayerId) eşlenir.</param>
/// <param name="Name">Oyuncunun adı; API'nin kısa adı firstname ile açılır (ör. "A. Şimşir" =&gt; "Aykut Şimşir"), açılamazsa kısa ad.</param>
/// <param name="Appearances">Oynadığı maç sayısı.</param>
/// <param name="Starts">İlk 11'de başladığı maç sayısı.</param>
/// <param name="Minutes">Toplam süre (dakika).</param>
/// <param name="Goals">Gol sayısı.</param>
/// <param name="Assists">Asist sayısı.</param>
/// <param name="Rating">Maç başına ortalama puan (API-Football); yoksa null.</param>
/// <param name="Tackles">Top kapma (tackles.total).</param>
/// <param name="Interceptions">Top kesme / araya girme (tackles.interceptions).</param>
/// <param name="Dribbles">Başarılı çalım (dribbles.success).</param>
/// <param name="PenaltiesScored">Penaltıdan attığı gol (penalty.scored); takımın penaltıcısı bundan bulunur. Kaynak vermiyorsa null (Bzzoiro).</param>
/// <param name="PenaltiesMissed">Kaçırdığı penaltı (penalty.missed).</param>
public sealed record PlayerSeasonStats(int PlayerId, string Name, int Appearances, int Starts, int Minutes, int Goals, int Assists, double? Rating,
    int Tackles = 0, int Interceptions = 0, int Dribbles = 0, int? PenaltiesScored = null, int PenaltiesMissed = 0);

/// <summary>
/// Takımın öne çıkan oyuncusu (form satırında taşınır, gerekçe kartında kullanılır).
/// </summary>
/// <param name="PlayerId">API-Football oyuncu numarası.</param>
/// <param name="Name">Oyuncunun adı.</param>
/// <param name="Starts">Bu sezon ilk 11'de başladığı maç sayısı.</param>
/// <param name="TeamMatches">Takımın bu sezon oyuncu istatistiklerinde görünen en yüksek maç sayısı (ilk 11 oranı için payda).</param>
/// <param name="Goals">Bu sezon gol sayısı.</param>
/// <param name="Assists">Bu sezon asist sayısı.</param>
/// <param name="Rating">Maç başına ortalama puan; yoksa null.</param>
/// <param name="Roles">
/// Takımda lider olduğu alanlar (KeyPlayerRoles): en golcü, en çok asist, en çok top kapan, en çok top kesen, en çok çalım atan.
/// Değeri 0 olan alanda lider sayılmaz; lider yoksa boş.
/// </param>
public sealed record KeyPlayer(int PlayerId, string Name, int Starts, int TeamMatches, int Goals, int Assists, double? Rating,
    IReadOnlyList<string>? Roles = null);

/// <summary>
/// KeyPlayer.Roles değerleri; ekranda "takımın en golcüsü" gibi yazılır.
/// </summary>
public static class KeyPlayerRoles
{
    public const string TopScorer = "topScorer";
    public const string TopAssister = "topAssister";
    public const string TopTackler = "topTackler";
    public const string TopInterceptor = "topInterceptor";
    public const string TopDribbler = "topDribbler";
}
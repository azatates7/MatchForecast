namespace MatchForecast.Models.Response;

/// <summary>
/// Tahminin yanındaki ek bilgiler (ForecastResult.Insights). Verisi olmayan bölüm boş liste ya da null'dır, ekranda gösterilmez.
/// </summary>
/// <param name="Scorers">Gol atma ihtimali en yüksek 4 oyuncu, iki takım birlikte (ScorerChances).</param>
/// <param name="Impacts">Her takımdan bir oyuncu: oynarsa / oynamazsa olasılıklar (PlayerImpacts).</param>
/// <param name="AiScores">Yapay zekaların skor tahminleri (asıl tahminden ve haberlerden); skoru bulunamayan model listede olmaz.</param>
/// <param name="Rotation">Ulusal kupada takımların yedek kadro ihtimali (CupRotations); lig maçında boş.</param>
/// <param name="Stakes">Maçın takımlar için önemi (SeasonStakes); lig maçı değilse boş.</param>
/// <param name="SetPieces">Takımların duran top verisi (SetPieces).</param>
/// <param name="Range">1 / X / 2 olasılıklarının belirsizlik aralığı (ForecastRanges).</param>
public sealed record MatchInsights(
    IReadOnlyList<ScorerChance> Scorers,
    IReadOnlyList<PlayerImpact> Impacts,
    IReadOnlyList<AiScore> AiScores,
    IReadOnlyList<CupRotation> Rotation,
    IReadOnlyList<TeamStakes> Stakes,
    IReadOnlyList<SetPieceStrength> SetPieces,
    ForecastRange? Range);

/// <summary>
/// Oyuncunun bu maçta gol atma ihtimali.
/// </summary>
/// <param name="Team">Takımı.</param>
/// <param name="PlayerId">API-Football oyuncu numarası.</param>
/// <param name="Player">Oyuncunun adı.</param>
/// <param name="Goals">Bu sezonki golü.</param>
/// <param name="Appearances">Bu sezon oynadığı maç.</param>
/// <param name="Probability">En az bir gol atma ihtimali (yüzde).</param>
/// <param name="Doubtful">Oynaması şüpheliyse true.</param>
public sealed record ScorerChance(string Team, int PlayerId, string Player, int Goals, int Appearances, int Probability, bool Doubtful = false);

/// <summary>
/// Bir oyuncunun oynaması ve oynamaması durumunda maçın olasılıkları.
/// </summary>
/// <param name="Team">Takımı.</param>
/// <param name="PlayerId">API-Football oyuncu numarası.</param>
/// <param name="Player">Oyuncunun adı.</param>
/// <param name="ContributionShare">Takımın gol ve asistlerindeki payı (yüzde).</param>
/// <param name="Doubtful">Oynaması şüpheliyse true.</param>
/// <param name="With">Oynarsa olasılıklar.</param>
/// <param name="Without">Oynamazsa olasılıklar.</param>
public sealed record PlayerImpact(string Team, int PlayerId, string Player, int ContributionShare, bool Doubtful, OutcomePercents With, OutcomePercents Without);

/// <summary>
/// 1 / X / 2 yüzdeleri; toplamı 100.
/// </summary>
/// <param name="Home">Ev sahibi.</param>
/// <param name="Draw">Beraberlik.</param>
/// <param name="Away">Deplasman.</param>
public sealed record OutcomePercents(int Home, int Draw, int Away);

/// <summary>
/// Bir yapay zekanın skor tahmini (90 dakika).
/// </summary>
/// <param name="Provider">"GPT", "Gemini", "Claude", "Grok" ya da "Kumru".</param>
/// <param name="Home">Ev sahibinin golü.</param>
/// <param name="Away">Deplasman takımının golü.</param>
/// <param name="Source">Skoru yayımlayan haber sitesi; skor modelin kendisinden geldiyse null.</param>
/// <param name="Url">Haberin adresi; skor modelin kendisinden geldiyse null.</param>
public sealed record AiScore(string Provider, int Home, int Away, string? Source = null, string? Url = null)
{
    public const string Gpt = "GPT";
    public const string Gemini = "Gemini";
    public const string Claude = "Claude";
    public const string Grok = "Grok";
    public const string Kumru = "Kumru";
}

/// <summary>
/// Kupa maçında takımın yedek kadroyla çıkma ihtimali.
/// </summary>
/// <param name="Team">Takım.</param>
/// <param name="Level">InsightLevels.</param>
/// <param name="Reasons">Nedenler (CupRotations sabitleri).</param>
/// <param name="Rested">Resmi 11 açıklandıysa dinlendirilen düzenli oyuncu sayısı; yoksa null.</param>
public sealed record CupRotation(string Team, string Level, IReadOnlyList<string> Reasons, int? Rested = null);

/// <summary>
/// Maçın takım için önemi, puan durumundan.
/// </summary>
/// <param name="Team">Takım.</param>
/// <param name="Kind">Durum (SeasonStakes sabitleri).</param>
/// <param name="Level">InsightLevels.</param>
/// <param name="Rank">Ligdeki sırası.</param>
/// <param name="MatchesLeft">Bu maç dahil kalan maçı.</param>
/// <param name="LeaderGap">Liderin kaç puan gerisinde; liderse eksi (en yakın rakibine farkı). Eski kayıtta null.</param>
/// <param name="TopZone">Hedef bölge: "Europe" ya da "Promotion"; ligde yoksa null.</param>
/// <param name="InTop">Takım o bölgede mi; bölge yoksa ve eski kayıtta null.</param>
/// <param name="TopGap">Bölgedeyse dışındaki en yakın takıma, değilse bölgeye puan farkı (0 ya da pozitif); bölge yoksa null.</param>
/// <param name="DropGap">Düşme hattına puan farkı: üstündeyse pozitif, içindeyse negatif; bölge yoksa null.</param>
public sealed record TeamStakes(string Team, string Kind, string Level, int Rank, int MatchesLeft, int? LeaderGap = null, string? TopZone = null,
    bool? InTop = null, int? TopGap = null, int? DropGap = null);

/// <summary>
/// Takımın duran top verisi.
/// </summary>
/// <param name="Team">Takım.</param>
/// <param name="CornersFor">Son maçlarında maç başına kullandığı korner; bilinmiyorsa null.</param>
/// <param name="CornersAgainst">Son maçlarında maç başına rakibine verdiği korner; bilinmiyorsa null.</param>
/// <param name="Matches">Korner ortalamasının dayandığı maç sayısı.</param>
/// <param name="PenaltyGoals">Bu sezon penaltıdan attığı gol; bilinmiyorsa null.</param>
/// <param name="Level">InsightLevels, korner ortalamasına göre; korner bilinmiyorsa null.</param>
/// <param name="PenaltiesMissed">Bu sezon kaçırdığı penaltı; bilinmiyorsa ve eski kayıtta null.</param>
/// <param name="GoalTypes">Lig gollerinin türü; yalnızca Süper Lig ve 1. Lig takımlarında, bilinmiyorsa null.</param>
public sealed record SetPieceStrength(string Team, double? CornersFor, double? CornersAgainst, int Matches, int? PenaltyGoals, string? Level,
    int? PenaltiesMissed = null, GoalTypes? GoalTypes = null);

/// <summary>
/// Takımın bu sezon ligde attığı gollerin türü (TFF maç sayfaları); rakibin kendi kalesine attıkları sayılmaz.
/// </summary>
/// <param name="Matches">Sayfası okunan lig maçı.</param>
/// <param name="Foot">Ayakla (penaltı hariç).</param>
/// <param name="Header">Kafayla.</param>
/// <param name="Penalty">Penaltıdan.</param>
public sealed record GoalTypes(int Matches, int Foot, int Header, int Penalty);

/// <summary>
/// Olasılıkların belirsizlik aralığı (yaklaşık %80).
/// </summary>
/// <param name="Low">Alt sınırlar; toplamı 100 değildir.</param>
/// <param name="High">Üst sınırlar.</param>
/// <param name="Level">InsightLevels: belirsizliğin büyüklüğü.</param>
/// <param name="Reasons">Aralığı genişleten nedenler (ForecastRanges sabitleri).</param>
public sealed record ForecastRange(OutcomePercents Low, OutcomePercents High, string Level, IReadOnlyList<string> Reasons);

/// <summary>
/// Ek bilgilerdeki düzeyler.
/// </summary>
public static class InsightLevels
{
    public const string Low = "Low";
    public const string Medium = "Medium";
    public const string High = "High";
}

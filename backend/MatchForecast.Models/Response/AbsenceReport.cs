using MatchForecast.Models.Common;

namespace MatchForecast.Models.Response;

/*
 * Bir maç için eksik oyuncu raporu. Maç günü resmi açıklamalar (kulüp, lig/federasyon, UEFA, basın toplantısı) web araması ile taranarak oluşturulur; elle girilmez.
 * State:
 *   - "Pending": maç gününe Absences:PreliminaryDaysAhead günden fazla var (veya ön bilgi kapalı); arama yapılmaz.
 *   - "Preliminary": maç günü değil; şu ana kadar açıklanan eksikler tarandı (ön bilgi). Günde bir yenilenir (Absences:PreliminaryCacheHours), maç günü ayrıca taranır ("Ready" olur); ekranda "maç günü yeniden kontrol edilecek" notu çıkar.
 *   - "Ready": maç günü tarandı; Players boş olabilir (resmi açıklamada eksik bulunamadı).
 *   - "Unavailable": özellik kapalı ya da arama başarısız; model ve ekran bu konuda varsayım yapmaz.
 * Broadcast: maçı Türkiye'de yayınlayan kanal ("beIN SPORTS 1"); aynı aramada bulunur, emin olunmazsa null. Başlıkta gösterilir.
 * Referee: aynı aramada (ön bilgi veya maç günü) bulunan hakem bilgisi (ek arama yapılmaz). Bulunamadıysa null; o durumda ekranda hakem bölümü ve prompt'ta hakem satırı olmaz. Sources her ikisinin kaynaklarını içerir.
 * Form: aynı aramada bulunan takımların güncel form verisi (ek arama yapılmaz). Bulunamayan takım listede yer almaz; liste boşsa prompt'ta form satırı olmaz.
 * Lineups: aynı aramada bulunan basının muhtemel 11'leri (Kind = "Probable"); bulunamayan takım listede yer almaz.
 * GlobalInterest: maçın dünya genelindeki ilgisi 0-100 (derbi, final, zirve yarışı, kulüplerin küresel taraftar kitlesi); aynı aramada modelin verdiği puan, okunamazsa null. Ana sayfadaki "Günün öne çıkan maçları" sırası için kullanılır.
 * ClosedDoors: maç seyircisiz oynanacaksa true (aynı aramada, yalnızca açıkça duyurulduysa); aksi halde null. Ev sahibi avantajı azaltılır (VenueEffect).
 * AiScores: basının yayımladığı yapay zeka skorları (aynı aramada, haber sayfasında doğrulanmış, kaynağıyla); yoksa null. Ekranda MatchInsights.AiScores üzerinden gösterilir.
 * Penalties: takımların bu sezonki penaltıları (aynı aramada); yalnızca oyuncu istatistiğinde yoksa sorulur, bulunamazsa null.
 */
public sealed record AbsenceReport(
    string State,
    IReadOnlyList<TeamAbsence> Players,
    IReadOnlyList<AbsenceSource> Sources,
    DateTimeOffset? CheckedAt,
    RefereeInfo? Referee = null,
    IReadOnlyList<TeamForm>? Form = null,
    IReadOnlyList<TeamLineup>? Lineups = null,
    string? Broadcast = null,
    int? GlobalInterest = null,
    bool? ClosedDoors = null,
    IReadOnlyList<AiScore>? AiScores = null,
    IReadOnlyList<TeamPenalties>? Penalties = null)
{
    public const string Pending = "Pending";
    public const string Preliminary = "Preliminary";
    public const string Ready = "Ready";
    public const string Unavailable = "Unavailable";

    public static AbsenceReport PendingReport() => new(Pending, [], [], null);

    // Tarama yapıldı (ön bilgi veya maç günü): eksik listesi, hakem ve form kullanılabilir.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsResearched => State is Ready or Preliminary;
    public static AbsenceReport UnavailableReport() => new(Unavailable, [], [], null);
}

/// <summary>
/// Takımın bu sezonki penaltıları (web araması); seri penaltı atışları sayılmaz.
/// </summary>
/// <param name="Team">Fikstürdeki takım adı.</param>
/// <param name="Scored">Attığı penaltı.</param>
/// <param name="Missed">Kaçırdığı penaltı; bilinmiyorsa null.</param>
/// <param name="Taker">Birinci penaltıcısı; bilinmiyorsa null.</param>
/// <param name="TakerGoals">Penaltıcının attığı penaltı; bilinmiyorsa null.</param>
public sealed record TeamPenalties(string Team, int Scored, int? Missed, string? Taker, int? TakerGoals);

/// <summary>
/// Bir takımın maçta oynayamayacak ya da durumu şüpheli oyuncusu.
/// </summary>
/// <param name="Team">Fikstürdeki ev veya deplasman takımının adı (birebir).</param>
/// <param name="Player">Oyuncunun adı (modelin yazdığı ya da kadrodaki tam ad).</param>
/// <param name="Status">"Suspended" (cezalı), "NotInSquad" (kadroda yok: UEFA listesi, kontenjan, teknik karar), "Injured" (sakat, oynamayacak), "Doubtful" (şüpheli: yetişme ihtimali var / kesinleşmedi).</param>
/// <param name="Reason">Eksikliğin kısa nedeni, Türkçe ve İngilizce (ör. "Diz sakatlığı").</param>
/// <param name="PlayerId">Takım kadrosunda (API-Football /players/squads) eşleşen oyuncunun id'si; eşleşmediyse null.</param>
/// <param name="Position">Kadrodaki mevki: "Goalkeeper" | "Defender" | "Midfielder" | "Attacker"; bilinmiyorsa null.</param>
/// <param name="Number">Forma numarası; bilinmiyorsa null.</param>
/// <param name="Photo">Oyuncu fotoğrafının adresi (API-Football media); eşleşmediyse null, ekranda baş harfler gösterilir.</param>
/// <param name="ContributionShare">Takımın bu sezonki gol + asistlerindeki payı (0-1); bilinmiyorsa null.</param>
/// <param name="MinutesShare">Takımda en çok oynayan oyuncuya göre süre payı (0-1); bilinmiyorsa null.</param>
public sealed record TeamAbsence(string Team, string Player, string Status, LocalizedText Reason,
    int? PlayerId = null, string? Position = null, int? Number = null, string? Photo = null,
    double? ContributionShare = null, double? MinutesShare = null)
{
    public const string Suspended = "Suspended";
    public const string NotInSquad = "NotInSquad";
    public const string Injured = "Injured";
    public const string Doubtful = "Doubtful";
}

/*
 * Maçın hakemi ve kart eğilimi. Name dışındaki her alan bulunamadıysa null'dır (uydurulmaz, ekranda gösterilmez).
 * Ortalamalar maç başınadır; Matches bunların dayandığı maç sayısı (tercihen bu sezon, tüm organizasyonlar).
 * Strictness kodda sarı kart ortalamasından hesaplanır (modelin yorumuna bırakılmaz):
 *   "Strict" (>= 5.0 sarı), "Lenient" (< 3.5 sarı), arası "Balanced"; ortalama yoksa null.
 * Var / Avar: maça atanan VAR ve yardımcı VAR (AVAR) hakemi; açıklanmadıysa null. Yalnızca ekranda gösterilir, tahmin isteğine eklenmez (VAR'ın tahmine etkisi küçük, istatistikleri düzenli yayınlanmıyor).
 * Photo / PhotoSource: hakem fotoğrafı ve Wikimedia Commons atıf sayfası; önbellekte saklanmaz, tahmin gösterilirken eklenir (ForecastService.WithRefereePhotoAsync). Bulunamazsa null.
 * Country: hakemin ülkesinin bayrak kodu ("tr", "gb-eng"), web aramasından. Ekranda önce API-Football'daki ülke (MatchSummary.RefereeCountry) kullanılır; API ülke vermezse bu.
 */
public sealed record RefereeInfo(
    string Name,
    int? Matches,
    double? YellowPerMatch,
    double? RedPerMatch,
    double? PenaltiesPerMatch,
    double? FoulsPerMatch,
    LocalizedText? Style,
    string? Strictness,
    string? Var = null,
    string? Avar = null,
    string? Photo = null,
    string? PhotoSource = null,
    string? Country = null)
{
    public const string Strict = "Strict";
    public const string Balanced = "Balanced";
    public const string Lenient = "Lenient";

    public static string? StrictnessFor(double? yellowPerMatch) => yellowPerMatch switch
    {
        null => null,
        >= 5.0 => Strict,
        < 3.5 => Lenient,
        _ => Balanced
    };
}

/*
 * Takımın bu sezonki güncel formu. Team dışındaki her alan bulunamadıysa null'dır (uydurulmaz).
 * - Last5: son 5 resmi maç, en yeni önce, W/D/L harfleriyle (ör. "WWDLW"). API-Football (RecentForm); yoksa Gemini.
 * - LeaguePosition ve Venue*: API-Football puan durumundan (StandingsForm): sıra ve bu maçtaki sahaya göre (ev sahibi için iç saha, deplasman takımı için deplasman) maç sayısı ile maç başına attığı / yediği gol. Tablo yoksa (kupa) null.
 * - LastMatchDate / LastMatchCompetition: bu maçtan önceki son resmi maçın tarihi ve turnuvası (tüm organizasyonlar); dinlenme süresi bundan kodda hesaplanır. API-Football'dan; yoksa Gemini. Tarih maçtan önce ve en fazla 30 gün önce değilse atılır.
 * - SquadValueEur: kadronun toplam piyasa değeri (euro), statik dosyadan (SquadValues, Data/squad-values.json); takım dosyada yoksa null. Ekranda her ligde gösterilir, tahmin prompt'una yalnızca UEFA turnuvalarında girer.
 * - Recent: Last5'in maçları (rakip, saha, skor; en yeni önce). API-Football (RecentForm); Gemini formunda ve eski kayıtlarda null.
 *   Prompt'ta harf dizisi yerine "G 3-1 Samsunspor (iç saha)" biçiminde yazılır.
 * - PreviousMeeting: eleme turunda iki takımın aynı turnuvadaki önceki karşılaşması (iki ayaklı eşleşmenin ilk maçı), takımın gözünden; yoksa null. Yalnızca ev sahibinin satırında doldurulur (prompt tek satır yazar).
 * - Points / Played / PointsToLeader / RelegationMargin / Zone: puan durumundan motivasyon bilgisi (StandingsForm). RelegationMargin: takım küme düşme bölgesinin üstündeyse bölgedeki ilk takımdan puan farkı (pozitif), bölgedeyse güvenli sıradaki takıma göre farkı (negatif); tabloda küme düşme bölgesi yoksa null. Zone: takımın satırındaki API açıklaması ("Promotion - Champions League").
 * - VenueForm: bu maçtaki sahaya göre (ev sahibi için iç saha, deplasman takımı için deplasman) maç öncesi son en çok 5 LİG maçının sonucu, en yeni önce (ör. "WWDW"); kupa ve Avrupa maçları sayılmaz. API-Football son 20 maçından; yoksa null.
 * - Streaks: maç öncesi seriler (üst üste galibiyet, yenilmezlik, gol atma, gol yememe, galibiyetsizlik, gol yeme). Son 10 maçla sınırlıdır; skor bilinmiyorsa gol serileri 0.
 * - KeyPlayers: bu sezonun öne çıkan oyuncuları (ilk 11'de en çok başlayanlar ve en golcüler; API-Football players).
 *   Gerekçe kartı kilit oyuncu eksiğini ve formdaki oyuncuyu bundan çıkarır. Yoksa null.
 * - NextMatch: takımın bu maçtan sonraki ilk resmi maçı (birkaç gün sonra daha önemli maçı olan takım rotasyon yapabilir); yoksa null.
 * - RestedRegulars: resmi ilk 11 açıklandıysa, takımın sezonda düzenli ilk 11'de başlayan oyuncularından bu 11'de olmayan ve eksik listesinde de bulunmayanlar (dinlendirilmiş olabilir; RecentForm.RestedRegulars). Resmi 11 yoksa ya da düzenli oyuncular bilinmiyorsa null; boş liste "rotasyon yok" demektir.
 * PPDA kaldırıldı. xG: Gemini'nin aramasından değil, API-Football'un biten maç istatistiklerinden (expected_goals) takımın son 5 resmi maçı için ortalanır (XgFor atılan, XgAgainst rakibe verilen; XgMatches kaç maçın verisi olduğu). Yeterli maç verisi yoksa üçü de null (RecentXg).
 */
public sealed record TeamForm(
    string Team,
    string? Last5,
    int? LeaguePosition,
    int? VenueMatches,
    double? VenueGoalsFor,
    double? VenueGoalsAgainst,
    DateOnly? LastMatchDate = null,
    string? LastMatchCompetition = null,
    long? SquadValueEur = null,
    IReadOnlyList<TeamRecentMatch>? Recent = null,
    TeamRecentMatch? PreviousMeeting = null,
    int? Points = null,
    int? Played = null,
    int? PointsToLeader = null,
    int? RelegationMargin = null,
    string? Zone = null,
    string? VenueForm = null,
    FormStreaks? Streaks = null,
    IReadOnlyList<KeyPlayer>? KeyPlayers = null,
    TeamNextMatch? NextMatch = null,
    IReadOnlyList<string>? RestedRegulars = null,
    double? XgFor = null,
    double? XgAgainst = null,
    int? XgMatches = null)
{
    // Yalnızca kod içi kontrol; API cevabına ve önbelleğe yazılmaz.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasData => Last5 is not null || LeaguePosition is not null || VenueGoalsFor is not null
                           || VenueGoalsAgainst is not null || LastMatchDate is not null || SquadValueEur is not null;
}

/// <summary>
/// Aramanın dayandığı web kaynağı (Gemini grounding).
/// Url, Google'ın yönlendirme adresi olabilir.
/// </summary>
public sealed record AbsenceSource(string Title, string Url);

/// <summary>
/// Takımın maç öncesi serileri (en yeni maçtan geriye, üst üste); son 10 maçla sınırlıdır.
/// </summary>
/// <param name="Wins">Üst üste galibiyet.</param>
/// <param name="Unbeaten">Üst üste yenilmezlik (galibiyet ya da beraberlik).</param>
/// <param name="Scoring">Üst üste gol attığı maç.</param>
/// <param name="CleanSheets">Üst üste gol yemediği maç.</param>
/// <param name="Winless">Üst üste kazanamadığı maç.</param>
/// <param name="Conceding">Üst üste gol yediği maç.</param>
public sealed record FormStreaks(int Wins, int Unbeaten, int Scoring, int CleanSheets, int Winless, int Conceding);
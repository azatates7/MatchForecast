using System.Globalization;

namespace MatchForecast.Infrastructure.Redis;

/*
 * Redis anahtarlarının tek tanım yeri. Kod içinde anahtar metni yazılmaz; buradaki yöntemler kullanılır (Redis örnek öneki "MatchForecast:" RedisCacheService tarafından eklenir, burada yazılmaz).
 *
 * SÜRÜM KURALI (önbellekteki veri): saklanan türün biçimi ya da anlamı değişirse (alan eklendi / çıkarıldı, sıralama veya hesap değişti) ilgili sürüm burada bir artırılır. Eski kayıtlar okunmaz, süreleri dolunca kendiliğinden silinir; deploy sonrası önbelleği elle temizlemek gerekmez. Sürümün yanına neyin değiştiğini yazın. Yalnızca sona eklenen isteğe bağlı (null olabilen) alan eski kaydı bozmaz ama yeni alan o kayıtta boş kalır; dolu gelmesi gerekiyorsa yine artırın.
 * V2 (Java) bu anahtarların bir kısmını ortak kullanır (backendv2: V1Keys.java); birinin adı ya da sürümü değişirse orada da değiştirin (V1KeysTest karşılaştırır).
 *
 * Durum anahtarları (iş kilitleri, kota, DLQ işaretleri) veri değil, sürümlenmez; adlarını değiştirmek çalışan iş / kilit bilgisini kaybettirir.
 */
public static class CacheKeys
{
    // ---- API-Football verisi (ApiFootballOddsProvider) ----

    // Günün maç listesi ve tek maç (MatchSummary). LeagueId / Season eklendi (sürümsüz; eski kayıt en çok 30 dk yaşar).
    public static string Fixtures(DateOnly date) => $"fixtures:{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
    public static string Fixture(int fixtureId) => $"fixture:{fixtureId}";

    // v2: ilk yarı sonucu (First Half Winner) oranları v3: 2,5 alt, karşılıklı gol yok ve güncellenme zamanı
    public static string Odds(int fixtureId) => $"odds:v3:{fixtureId}";
    public static string Squad(int teamId) => $"squad:v1:{teamId}";
    // v2: baş harf yerine ilk ad ("O. Buruk" => "Okan Buruk") v3: süre 7 günden 1 güne indi; v2 kayıtları 7 günlük süreyle kalmasın.
    public static string Coach(int teamId) => $"coach:v3:{teamId}";
    // v2: maç kadrosunun yedekleri (substitutes); v1 kayıtlarında yedek yok.
    public static string Lineups(int fixtureId) => $"lineups:v2:{fixtureId}";
    public static string Injuries(int fixtureId) => $"injuries:v1:{fixtureId}";
    // v6: stat adı (VenueName; tarafsız saha tespiti için).
    // v5: turnuva numarası ve sezonu (LeagueId, Season; takımın kendi ligi için).
    // v4: lig maçı işareti (IsLeague) ve son 20 maç; v3 kayıtlarında işaret yok.
    public static string TeamRecent(int teamId) => $"team-recent:v6:{teamId}";
    public static string HeadToHead(int homeTeamId, int awayTeamId) => $"head-to-head:v1:{homeTeamId}:{awayTeamId}";
    public static string TeamNext(int teamId) => $"team-next:v1:{teamId}";
    // Biten maçın iki takımının xG'si (RecentXg); maç sonuçlanınca değişmediği için uzun süreli.
    public static string MatchXg(int fixtureId) => $"match-xg:v2:{fixtureId}";
    public static string Statistics(int fixtureId) => $"statistics:v1:{fixtureId}";
    public static string Events(int fixtureId) => $"events:v1:{fixtureId}";
    // v4: ilk 11 kadrodan (v3), açılmış adlar (v3), oyundan çıkma / girme dakikası ve atılma
    public static string PlayerRatings(int fixtureId) => $"player-ratings:v4:{fixtureId}";
    public static string PlayerNames(int teamId, int season) => $"player-names:v1:{teamId}:{season}";
    // v3: penaltı golleri (PenaltiesScored).
    public static string PlayerSeasonStats(int teamId, int season) => $"player-season:v4:{teamId}:{season}";
    // v2: satırlara iç saha / deplasman bölümü (Home / Away) eklendi.
    public static string Standings(int leagueId, int season) => $"standings:v2:{leagueId}:{season}";
    // Ligin bu sezon bitmiş maçları (hakem istatistiği) ve bitmiş maçın kart / penaltı sayıları.
    // v2: ilk yarı skoru eklendi.
    public static string SeasonFixtures(int leagueId, int season) => $"season-fixtures:v2:{leagueId}:{season}";
    // Ligin sezonundaki bitmiş maçların xG, korner ve sarı kart sayıları (tek kayıt; yeni maçlar eklenir).
    public static string SeasonStats(int leagueId, int season) => $"season-stats:v1:{leagueId}:{season}";
    public static string Discipline(int fixtureId) => $"discipline:v1:{fixtureId}";

    // Bzzoiro'nun seyrek değişen cevapları (ligler, sezonlar, hakem, stat, bitmiş maç); anahtar istek yolu.
    public static string Bzzoiro(string path) => $"bzzoiro:v1:{path}";

    // Bzzoiro'da olmayıp API-Football'dan eklenen maçlar (GapMatches).
    public static string GapDay(DateOnly date) => $"football-gap:v1:{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
    public static string GapFallback(string path) => $"football-gap:v1:path:{path}";
    public const string GapLock = "football-gap:lock";

    /*
     * Veri kaynağı değişince silinen kayıtlar (v1 ve v2, sürümden bağımsız): iki kaynağın oyuncu numaraları farklıdır, eski kadro yeni maçla eşleşmez.
     * Bitmiş maçın xG, kart ve sezon istatistikleri kalır: maç numarası iki kaynakta aynıdır, yeniden istemek gereksiz kota harcar.
     */
    public static readonly IReadOnlyList<string> SourceDependent =
    [
        "fixtures:", "fixture:", "odds:", "squad:", "coach:", "lineups:", "injuries:", "team-recent:", "team-next:", "head-to-head:", "statistics:",
        "events:", "player-ratings:", "ratings:", "player-names:", "player-season:", "standings:", "season-fixtures:"
    ];

    // ---- Diğer dış kaynaklar ----

    public static string Weather(int fixtureId, DateTimeOffset kickoff) =>
        $"weather:v1:{fixtureId}:{kickoff.ToString("yyyyMMddHH", CultureInfo.InvariantCulture)}";
    public static string WeatherGeo(string city, string country) =>
        $"weather:geo:v1:{city.ToLowerInvariant()}|{country.ToLowerInvariant()}";
    public static string RefereePhoto(string name) => $"referee-photo:v1:{name.ToLowerInvariant()}";

    // ---- Tahmin ve araştırma ----

    // v6: piyasa karşılaştırması, maç bağlamı (ForecastResult)
    public static string Forecast(int fixtureId) => $"forecast:v6:{fixtureId}";
    // Ana sayfa öne çıkan maç özeti (1/X/2, yayıncı, önem); tahmin kaydedilince silinir (ForecastService.SaveAsync).
    public static string FeaturedOutcome(int fixtureId) => $"featured:v1:{fixtureId}";
    // Gemini eksik oyuncu / hakem / form / ilgi araştırması: ön araştırma (günler önce) ve maç günü
    public static string AbsencesPreliminary(int fixtureId) => $"absences:v1:pre:{fixtureId}";
    public static string AbsencesMatchDay(int fixtureId) => $"absences:v1:{fixtureId}";
    // v2: son değerlendirilen maçlar (recent) eklendi; v3: sonraki sayfanın imleci (RecentNext); v4: ilk sayfa 5 maç; v5: öne çıkan tahmin (TopPick)
    public const string HomeAccuracy = "home:accuracy:v5";
    // Ana sayfa "Son değerlendirilen maçlar" listesinin tamamı (son 30 gün, en yeni önce); sayfalar bundan kesilir. HomeAccuracy ile aynı anda yazılır ve silinir. v2: öne çıkan tahmin.
    public const string HomeAccuracyRecent = "home:accuracy:recent:v2";
    // Giriş ekranı: 30 günlük isabet ve son değerlendirilen maçın sonucu. HomeAccuracy ile aynı anda silinir.
    public const string LoginShowcase = "login:showcase:v1";
    // Yapay zeka sohbetinin cevabı; anahtar prompt'un tamamının özeti (soru + kullanılan kayıtlar + dil).
    public static string AskAnswer(string promptHash) => $"ask:v1:{promptHash}";
    // Elle girilen maç bilgisi düzeltmeleri (match_overrides; fikstür => yayıncı). Panelden kayıtta silinir (MatchOverrideStore).
    public const string MatchOverrides = "match-overrides:v1";
    // Yayıncıların kendi sayfalarındaki kanallar (fikstür => kanal; BroadcastPages) ve sayfaların yakında okunduğu işareti.
    public const string BroadcastPages = "broadcast-pages:v1";
    public const string BroadcastPagesChecked = "broadcast-pages:checked";
    // Haber sitelerinde bulunan yapay zeka skor haberleri (ScoreNews) ve sitelerin yakında okunduğu işareti; V2 ile ortak.
    public const string ScoreNews = "score-news:v1";
    public const string ScoreNewsChecked = "score-news:checked";
    // Haber sitelerindeki maç haberlerinin adresleri ve maçın haberlerindeki eksik oyuncu satırları (AbsenceNews); V2 ile ortak.
    public const string MatchNews = "match-news:v1";
    public static string AbsenceNews(int fixtureId) => $"absence-news:v1:{fixtureId}";
    // Türkiye liglerinin teknik direktörleri (CoachPages; eski hocalar da saklanır) ve sayfaların yakında okunduğu işareti.
    public const string CoachPages = "coach-pages:v1";
    public const string CoachPagesChecked = "coach-pages:checked";
    // TFF'nin sayfasındaki hakem atamaları (fikstür => hakem, VAR, AVAR; RefereePages) ve sayfanın yakında okunduğu işareti.
    public const string RefereePages = "referee-pages:v1";
    public const string RefereePagesChecked = "referee-pages:checked:v2";

    // Maçın TFF sayfasında kadroya yakında bakıldığı işareti (LineupPages).
    public static string LineupPageChecked(int fixtureId) => $"lineup-page:checked:{fixtureId}";

    // TFF: ligin oynanmış maçları ve maçın gol türleri (GoalTypePages); V2 ile ortak.
    public static string GoalTypeMatches(int pageId) => $"goal-types:matches:v1:{pageId}";
    public static string GoalTypesOfMatch(int matchPageId) => $"goal-types:match:v1:{matchPageId}";

    // ---- Durum: kilitler, işler, kota, DLQ (sürümlenmez) ----

    public static string ForecastLock(int fixtureId) => $"forecast:lock:{fixtureId}";
    public const string DailyForecastHistory = "jobs:daily-forecasts:history";
    public const string DailyForecastLegacyLastRun = "jobs:daily-forecasts:last";
    public const string DailyForecastRunning = "jobs:daily-forecasts:running";
    public const string PreMatchRunning = "jobs:pre-match:running";
    public static string PreMatchDone(int fixtureId) => $"jobs:pre-match:done:{fixtureId}";
    public const string FavoriteNotifyRunning = "jobs:favorite-notify:running";
    public const string HalfTimeRunning = "jobs:half-time:running";
    public static string HalfTimeDone(int fixtureId) => $"jobs:half-time:done:{fixtureId}";
    public const string ApiFootballQuota = "apifootball:quota";
    public const string BzzoiroQuota = "bzzoiro:quota";
    public static string ApiFootballQuotaWarned(DateTimeOffset now, string level) =>
        $"apifootball:quota:warned:{now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}:{level}";
    public static string KafkaDlqReplayed(int partition, long offset) => $"kafka:dlq:replayed:{partition}:{offset}";
    public static string KafkaDlqDismissed(int partition, long offset) => $"kafka:dlq:dismissed:{partition}:{offset}";
}
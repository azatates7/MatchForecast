namespace MatchForecast.Api.Options;

/*
 * Tahmin üretim ayarları (Forecast bölümü).
 * - PredictionCount: Listelenecek tahmin sayısı.
 * - MinPickProbability / MaxPickProbability: Önce bu banttaki seçenekler seçilir. %85 üstü seçenekler (ör. Çifte Şans 1X)
 *   çok güvenli ama az bilgi verir, %55 altı ise zayıftır. Bantta yeterli seçenek yoksa liste banda en yakın
 *   seçeneklerle tamamlanır. Bandı kapatmak için 0 ve 100 verin.
 * - MinShownProbability: Kesin alt sınır; bu olasılığın altındaki seçenekler (ör. %44) tamamlama aşamasında da hiç
 *   listelenmez. Varsayılan 51: yalnızca %50'nin üzerindekiler. Yeterli seçenek yoksa liste PredictionCount'tan kısa olur.
 * - BttsMinProbability: Karşılıklı gol (KG Var / KG Yok) için ayrı alt sınır (varsayılan 52); altındaki KG seçeneği
 *   listeye hiç girmez (yazı-tura yakınlığındaki KG tahminleri isabeti düşürür).
 * - DixonColesRho: Skor tablosu düzeltmesi (ScoreMatrix). Negatif değer 0-0 ve 1-1'i artırır, 1-0 / 0-1'i azaltır;
 *   bağımsız Poisson'un beraberliği düşük hesaplamasını giderir. Literatürde genelde -0,05 ile -0,15 arası bulunur;
 *   0 = düzeltme yok. -0,2 ile 0 arasında olmalı.
 * - CornersDispersion / YellowCardsDispersion: Negatif binom dağılım parametresi (r). Varyans = λ + λ²/r; küçük r daha
 *   geniş dağılım demektir. 0 = Poisson. Varsayılanlar yaklaşık değerlerdir; isabet raporundaki korner/kart
 *   kalibrasyonuna göre ayarlanabilir (seçenekler gerçekleşenden iddialıysa r düşürülür).
 * - MarketComparison / MarketWeight: Tahmin üretilirken maç öncesi oranlar (API-Football, bahis şirketlerinin ortalaması)
 *   alınır ve model ile karşılaştırılır. Harman = (1 - w) × model + w × piyasa. Şimdilik yalnızca forecast.market yetkisi
 *   olanlara gösterilir; tahmin listesi model olasılıklarıyla seçilir. 0 ile 1 arasında olmalı.
 * - Max*: Modelden gelen beklenen değerlerin üst sınırları. Gerçekçi maç değerlerinin çok üzerindedir; amaç yalnızca
 *   modelin bariz hatalarını (ör. 25 korner) yakalamak.
 */
public sealed class ForecastOptions
{
    public const string Section = "Forecast";

    public int PredictionCount { get; set; } = 10;
    public int MinPickProbability { get; set; } = 55;
    public int MaxPickProbability { get; set; } = 92;
    public int MinShownProbability { get; set; } = 51;
    public int BttsMinProbability { get; set; } = 52;

    public double DixonColesRho { get; set; } = -0.10;
    public double CornersDispersion { get; set; } = 40;
    public double YellowCardsDispersion { get; set; } = 20;

    public bool MarketComparison { get; set; } = true;
    public double MarketWeight { get; set; } = 0.5;

    public double MaxTeamGoals { get; set; } = 5;
    public double MaxFirstHalfGoals { get; set; } = 4;
    public double MaxCorners { get; set; } = 20;
    public double MaxYellowCards { get; set; } = 10;
    public double MaxRedCards { get; set; } = 1.5;
    public double MaxPenalties { get; set; } = 1.5;

    // Kullanıcı başına günde analiz edilebilecek farklı maç sayısı (İstanbul gününe göre). Admin, misafir ve forecast.unlimited yetkisi olanlar muaftır. 0 = sınır yok. Ayrıntılar ForecastDailyLimit'te.
    public int DailyMatchLimit { get; set; } = 5;

    /*
     * Maç öncesi tekil yeniden analiz (PreMatchRefreshJob, Hangfire; DailyForecast:Enabled=false ise çalışmaz).
     * Analizi olan (forecasts tablosunda kaydı bulunan) maçlar başlamadan PreMatchMinutes dakika önce eksik oyuncu, muhtemel / resmi 11 ve tahmin yeniden üretilir. Aynı anda başlayan maçlar PreMatchParallelism kadar paralel işlenir.
     * Resmi 11 de maçtan PreMatchMinutes önce sorgulanmaya başlar (açıklanmadıysa 5 dk'da bir).
     */
    public bool PreMatchRefresh { get; set; } = true;
    public int PreMatchMinutes { get; set; } = 60;
    public int PreMatchParallelism { get; set; } = 2;

    /*
     * İkinci yarı analizi: devre arasında maç başına BİR KEZ üretilir, sonra değiştirilmez.
     * - SecondHalf: özellik açık/kapalı.
     * - Otomatik üretim yok: kullanıcı devre arasında ister ya da admin HalfTimeAnalysisJob'ı panelden elle başlatır.
     * - SecondHalfOpenToAll: true iken herkes görür ve üretebilir; false iken forecast.second-half yetkisi gerekir
     *   (ör. Pro üyelik grubuna verilir).
     */
    public bool SecondHalf { get; set; } = true;
    public bool SecondHalfOpenToAll { get; set; } = true;

    /*
     * Yayıncı kanalı elle düzeltme: fikstür numarası → kanal adı. Gemini araştırması kanalı bulamadığında ya da yanlış
     * bulduğunda maç başlığında ve ana sayfa kartında bu değer gösterilir (okunurken uygulanır; kayıtlı tahmin, maç öncesi
     * yenileme ve önbellek değişmez). app_settings'e "Forecast:BroadcastOverrides:<fikstürId>" anahtarıyla eklenir; ayarlar
     * açılışta okunduğu için API yeniden başlatılmalı. Maç geçtikten sonra satır silinebilir.
     */
    public Dictionary<int, string> BroadcastOverrides { get; set; } = [];

    public string? BroadcastFor(int fixtureId) =>
        BroadcastOverrides.TryGetValue(fixtureId, out var channel) && !string.IsNullOrWhiteSpace(channel) ? channel.Trim() : null;
}
namespace MatchForecast.Api.Options;

/*
 * Tahmin üretim ayarları (Forecast bölümü).
 * - PredictionCount: Listelenecek tahmin sayısı.
 * - MinPickProbability / MaxPickProbability: Önce bu banttaki seçenekler seçilir. %85 üstü seçenekler (ör. Çifte Şans 1X) çok güvenli ama az bilgi verir, %55 altı ise zayıftır. Bantta yeterli seçenek yoksa liste banda en yakın seçeneklerle tamamlanır. Bandı kapatmak için 0 ve 100 verin.
 * - MinShownProbability: Kesin alt sınır; bu olasılığın altındaki seçenekler (ör. %44) tamamlama aşamasında da hiç listelenmez. Varsayılan 51: yalnızca %50'nin üzerindekiler. Yeterli seçenek yoksa liste PredictionCount'tan kısa olur.
 * - BttsMinProbability: Karşılıklı gol (KG Var / KG Yok) için ayrı alt sınır (varsayılan 52); altındaki KG seçeneği listeye hiç girmez (yazı-tura yakınlığındaki KG tahminleri isabeti düşürür).
 * - GroupMinProbability: Tahmin grubuna göre ayrı alt sınır; BttsMinProbability'nin genellemesi. Grup adları ForecastCatalog'dakilerdir: "MatchWinner", "DoubleChance", "BothTeamsScore", "FirstHalfWinner", "FirstHalfGoal" ve alt/üst çizgilerinde metrik adı ("TotalGoals", "FirstHalfGoals", "SecondHalfGoals", "HomeGoals", "AwayGoals", "YellowCards"). İsabet raporunda verilen güvenin altında tutan gruplar için yükseltilir. Boş: yalnızca MinShownProbability.
 * - Calibration: Seçilen tahminlerin olasılığı geçmiş isabete göre düzeltilir (ForecastCalibration). CalibrationDays: kaç günlük kayıttan öğrenilir; CalibrationMinSamples: bir aralığın düzeltilmesi için gereken en az tahmin; CalibrationStrength: düzeltmeyi örnek sayısına göre yumuşatır (n / (n + güç)); CalibrationMaxShift: en fazla kaç puan; CalibrationRefreshHours: tablo kaç saatte bir yeniden kurulur.
 * - GoalBaseline: Ev / deplasman gol beklentisi veriden hesaplanır (GoalBaseline) ve prompt'a başlangıç noktası olarak girer; modelin değeri bu değerden en fazla GoalBaselineMaxDeviation (oran, 0,2 = %20) sapabilir. GoalBaselineShrinkMatches: az maçlı takımın oranlarını lig ortalamasına çeken maç sayısı (oran ağırlığı = maç / (maç + bu sayı)). GoalBaselineMinLeagueMatches: lig ortalaması için puan durumunda gereken en az iç saha maçı; yoksa (kupa, sezon başı) yalnızca model.
 * - SeasonRatings: beklenti ligin maç maç verisinden hesaplanır (SeasonRatings); false ise yalnızca puan durumundan. GoalBaselineHalfLifeDays: maçın ağırlığının yarıya indiği gün. GoalBaselineXgWeight: gol yerine xG'nin payı (0-1). GoalBaselineEloWeight: rakip gücünün (Elo) payı (0-1). GoalBaselineCupMaxDeviation: kupa / Avrupa maçında modelin sapma payı (hesap daha kaba).
 * - StatsShrinkMatches / StatsMaxDeviation: korner, sarı kart ve ilk yarı golünde takım ortalamasının lig ortalamasına çekilme gücü ve modelin en fazla sapması. Sarı kartta hakemin ortalaması da aynı güçle çekilip beklentiye katılır.
 * - AbsenceWeight: kesin eksiklerin gol + asist payının bu kadarı takımın gol beklentisinden düşer (AbsenceImpact).
 * - KeeperAbsenceWeight / DefenceAbsenceWeight: düzenli kaleci ve savunma eksikleri rakibin gol beklentisini en fazla bu kadar artırır (AbsenceImpact.OpponentFactor).
 * - LineupWeight: resmi 11'in gol + asist payı alışılmış 11'den farklıysa farkın bu kadarı takımın gol beklentisine yansır (LineupStrength); 0 = kapalı.
 * - HeadToHeadWeight: aynı ligdeki son 5 karşılaşmanın ağırlığı (HeadToHead). DerbyCardFactor: büyük rekabette sarı kart artışı (Derbies). İkisi de 0 = kapalı.
 * - SecondLegWeight: iki maçlı UEFA eşleşmesinin rövanşında ilk maçta geride kalan takımın gol beklentisinin artışı (SecondLeg); 0 = kapalı.
 * - ResultMarketWeight: maç sonu gol beklentisinde piyasanın payı (MarketBlender.BlendGoals); 0 = kapalı.
 * - DixonColesRho: Skor tablosu düzeltmesi (ScoreMatrix). Negatif değer 0-0 ve 1-1'i artırır, 1-0 / 0-1'i azaltır; bağımsız Poisson'un beraberliği düşük hesaplamasını giderir. Literatürde genelde -0,05 ile -0,15 arası bulunur;
 *   0 = düzeltme yok. -0,2 ile 0 arasında olmalı.
 * - CornersDispersion / YellowCardsDispersion: Negatif binom dağılım parametresi (r). Varyans = λ + λ²/r; küçük r daha geniş dağılım demektir. 0 = Poisson. Varsayılanlar yaklaşık değerlerdir; isabet raporundaki korner/kart kalibrasyonuna göre ayarlanabilir (seçenekler gerçekleşenden iddialıysa r düşürülür).
 * - MarketComparison / MarketWeight: Tahmin üretilirken maç öncesi oranlar (API-Football, bahis şirketlerinin ortalaması) alınır ve model ile karşılaştırılır. Harman = (1 - w) × model + w × piyasa. Misafir dışında herkese gösterilir (misafire forecast.market yetkisiyle); MarketWeight karşılaştırma tablosunda ve ilk yarı sonucunda kullanılır, maç sonu için ResultMarketWeight geçerlidir. 0 ile 1 arasında olmalı.
 * - Max*: Modelden gelen beklenen değerlerin üst sınırları. Gerçekçi maç değerlerinin çok üzerindedir; amaç yalnızca modelin bariz hatalarını (ör. 25 korner) yakalamak.
 */
public sealed class ForecastOptions
{
    public const string Section = "Forecast";

    public int PredictionCount { get; set; } = 10;
    public int MinPickProbability { get; set; } = 55;
    public int MaxPickProbability { get; set; } = 92;
    public int MinShownProbability { get; set; } = 51;
    public int BttsMinProbability { get; set; } = 52;
    public Dictionary<string, int> GroupMinProbability { get; set; } = new();

    public bool Calibration { get; set; } = true;
    public int CalibrationDays { get; set; } = 60;
    public int CalibrationMinSamples { get; set; } = 30;
    public double CalibrationStrength { get; set; } = 50;
    public double CalibrationMaxShift { get; set; } = 6;
    public int CalibrationRefreshHours { get; set; } = 6;

    public bool GoalBaseline { get; set; } = true;

    // Form satırına son 5 maçın xG ortalaması (RecentXg): maç başına 1 istek (biten maç için kalıcı önbellekli). Kota sıkışırsa false.
    public bool RecentXg { get; set; } = true;
    public double GoalBaselineMaxDeviation { get; set; } = 0.2;
    public double GoalBaselineShrinkMatches { get; set; } = 4;
    public int GoalBaselineMinLeagueMatches { get; set; } = 20;

    public bool SeasonRatings { get; set; } = true;
    public double GoalBaselineHalfLifeDays { get; set; } = 240;
    public double GoalBaselineXgWeight { get; set; } = 0.6;
    public double GoalBaselineEloWeight { get; set; } = 0.3;
    public double GoalBaselineCupMaxDeviation { get; set; } = 0.3;
    public double StatsShrinkMatches { get; set; } = 20;
    public double StatsMaxDeviation { get; set; } = 0.25;
    public double AbsenceWeight { get; set; } = 0.2;
    public double KeeperAbsenceWeight { get; set; } = 0.05;
    public double DefenceAbsenceWeight { get; set; } = 0.1;
    public double LineupWeight { get; set; } = 0.2;
    public double HeadToHeadWeight { get; set; } = 0.04;
    public double DerbyCardFactor { get; set; } = 0.25;
    public double SecondLegWeight { get; set; } = 0.15;

    public double DixonColesRho { get; set; } = -0.10;
    public double CornersDispersion { get; set; } = 40;
    public double YellowCardsDispersion { get; set; } = 20;

    public bool MarketComparison { get; set; } = true;
    public double MarketWeight { get; set; } = 0.5;
    public double ResultMarketWeight { get; set; } = 0.2;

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
    public int PreMatchMinutes { get; set; } = 45;
    public int PreMatchParallelism { get; set; } = 2;

    /*
     * İkinci yarı analizi: devre arasında maç başına BİR KEZ üretilir, sonra değiştirilmez.
     * - SecondHalf: özellik açık/kapalı.
     * - Otomatik üretim yok: kullanıcı devre arasında ister ya da admin HalfTimeAnalysisJob'ı panelden elle başlatır.
     * - SecondHalfOpenToAll: true iken herkes görür ve üretebilir; false iken forecast.second-half yetkisi gerekir (ör. Pro üyelik grubuna verilir).
     */
    public bool SecondHalf { get; set; } = true;
    public bool SecondHalfOpenToAll { get; set; } = true;

    // Yayıncı kanalını elle düzeltme artık admin panelinden (Maç bilgileri => match_overrides tablosu, MatchOverrideStore).
}
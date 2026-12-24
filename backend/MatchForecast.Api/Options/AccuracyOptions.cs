namespace MatchForecast.Api.Options;

/*
 * Tahmin isabet takibi (Accuracy bölümü). ResultSettlementWorker, biten maçların sonucunu API-Football'dan toplar.
 * - Enabled: Kapalıyken sonuç toplanmaz; rapor yalnızca önceden toplanmış sonuçları gösterir.
 * - IntervalMinutes: Toplama turları arası süre (30 dk; maç bitişinden en geç ~30 dk sonra sonuç görünür).
 * - MaxRequestsPerRun: Bir turda en fazla kaç API-Football isteği atılır. Her istek 20 maçı birden sorgular (fixtures?ids=...), 3 istek = 60 maç. Ücretsiz plan günlük 100 istekle sınırlı olduğu için düşük tutulur.
 * - LookbackDays: Başlama saatinden bu kadar gün sonra hâlâ sonucu alınamayan maç için denemekten vazgeçilir.
 * - PostponedLookbackDays: Ertelenen maç ("PST") 1-2 ay sonra da oynanabilir; asıl başlama saatinden bu kadar gün (120) boyunca tekrar sorulur.
 * - PostponedRecheckHours: Ertelenen maç en fazla bu kadar saatte (12) bir sorulur; her turda sorulup istek kotası harcanmaz.
 * - CardsLookbackDays / CardsRecheckHours: Skoru gelen ama sarı kartı henüz gelmeyen maç bu kadar gün (3) boyunca, bu kadar saatte (1) bir yeniden sorulur; sonra kartsız kalır.
 */
public sealed class AccuracyOptions
{
    public const string Section = "Accuracy";

    public bool Enabled { get; set; } = true;
    public int IntervalMinutes { get; set; } = 30;
    public int MaxRequestsPerRun { get; set; } = 3;
    public int LookbackDays { get; set; } = 7;
    public int PostponedLookbackDays { get; set; } = 120;
    public int PostponedRecheckHours { get; set; } = 12;
    public int CardsLookbackDays { get; set; } = 3;
    public int CardsRecheckHours { get; set; } = 1;
}
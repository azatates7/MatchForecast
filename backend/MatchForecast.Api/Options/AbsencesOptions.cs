namespace MatchForecast.Api.Options;

/*
 * Eksik oyuncu araştırması (Absences bölümü). Gemini'nin Google araması (grounding) ile maç günü resmi açıklamalar taranır.
 * - Enabled: Kapalıyken arama yapılmaz, rapor "Unavailable" döner. Google araması Gemini'nin ÜCRETLİ katmanını ister (ücretsiz katmanda 400 döner); faturalandırma açılmadan true yapılırsa her deneme "Unavailable" ile sonuçlanır.
 * - Model: Boşsa Ai:Gemini:Model kullanılır. Anahtar ve adres her zaman Ai:Gemini'den alınır (tahmin sağlayıcısı başka olsa da).
 * - PreliminaryDaysAhead: Maç gününden önce, maça en fazla bu kadar gün kalmışsa da arama yapılır ve rapor "Preliminary" (ön bilgi) olarak döner; o güne kadar açıklanan ceza ve sakatlıklar gösterilir, maç günü liste ayrıca taranır.
 *   0 = yalnızca maç günü arama. Varsayılan 2: daha önce çok az bilgi çıkıyor, maç gününe kadar her PreliminaryCacheHours'ta bir ücretli arama tekrarlanıyordu (30 iken bir maç için 30'a kadar arama).
 * - PreliminaryCacheHours: Ön bilginin yenilenme aralığı (en geç maç gününün başında, 00:00, biter). Maç birkaç gün sonraysa liste günde bir güncellenir; bu aralıktaki her yenileme bir arama demektir. Varsayılan 24.
 * - CacheMinutes: Maç günü aynı maç için aramanın tekrarlanma aralığı; tahmin önbelleği de maç günü bu süreyi aşmaz.
 *   Varsayılan 1440 (24 saat): gece işinin (00:15) araması bütün maç gününü kapsar. Gün içinde arama tekrarlanmaz; maça yakın son durum maç öncesi yenilemeyle (resmi 11, aramasız) gelir. 240 iken önbellek sabah düşüyor, maç öncesi yenileme ve "Eksikleri tamamla" aramayı / tahmini yeniden yapıyordu.
 * - SearchPricePer1K / FreeSearchesPerMonth: Google araması maliyeti (AI kullanım raporu için). Gemini 3 modelleri her arama sorgusunu ayrı faturalar; ayın ilk FreeSearchesPerMonth sorgusu ücretsizdir. Token maliyeti ayrıca Ai:Gemini:InputPricePer1M / OutputPricePer1M ile hesaplanır. Fiyat değişirse yalnızca bu ayarlar güncellenir.
 * - MonthlySearchLimit: Bu ay yapılan Google araması sorgusu bu sayıya ulaşınca arama durur (rapor "Unavailable", tahminler aramasız üretilir), ay başında kendiliğinden açılır. Varsayılan ücretsiz kota kadardır (ücret çıkmaz);
 *   0 = sınırsız. Sayaç ai_usages tablosundan okunur (AI kullanım raporundaki "Google araması" ile aynı sayı).
 * - PublishedScores: Süper Lig, Türkiye Kupası ve Türk takımının Avrupa maçında aynı aramada basının yayımladığı yapay zeka skorları da aranır (ayrı AI çağrısı yok, arama sorgusu artabilir). Yalnızca haberinde doğrulanan skor gösterilir.
 */
public sealed class AbsencesOptions
{
    public const string Section = "Absences";

    public bool Enabled { get; set; }
    public string Model { get; set; } = "";
    // Araştırma çağrısının (Google Search) düşünme seviyesi; boşsa modelin varsayılanı. Düşünme token'ları çıktı fiyatıyla faturalandığı için "low" (maliyetin çoğu bu çağrının çıktı token'ıydı). Kalite düşerse "medium" denenebilir.
    public string ThinkingLevel { get; set; } = "low";
    public int PreliminaryDaysAhead { get; set; } = 2;
    public int PreliminaryCacheHours { get; set; } = 24;
    public int CacheMinutes { get; set; } = 1440;
    public decimal SearchPricePer1K { get; set; } = 14m;
    public int FreeSearchesPerMonth { get; set; } = 5000;
    public int MonthlySearchLimit { get; set; } = 5000;
    public bool PublishedScores { get; set; } = true;
}
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Options;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.AI;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Api.Services.Absences;

public interface IAbsenceResearcher
{
    /// <summary>
    /// Maçın eksik oyuncu raporu: maç günü "Ready", yakın günlerde "Preliminary", daha ileride "Pending"; hata / kapalıysa "Unavailable".
    /// Hiçbir zaman exception fırlatmaz.
    /// </summary>
    /// <param name="match">Maç özet bilgisi</param>
    /// <param name="cancellationToken">İptal tokenı</param>
    /// <returns>Eksik oyuncu raporu</returns>
    Task<AbsenceReport> GetAsync(MatchSummary match, CancellationToken cancellationToken);
}

/*
 * Maç günü, Gemini'nin Google araması (tools: google_search) ile iki takımın eksik oyuncularını çıkarır.
 * - Maç gününe Absences:PreliminaryDaysAhead günden fazla varsa arama yapılmaz ("Pending").
 * - Bu aralıktaysa şu ana kadar açıklananlar taranır ("Preliminary", ön bilgi). Ön bilgi ayrı anahtarla Absences:PreliminaryCacheHours (en geç maç gününün başına) kadar önbellekte kalır, sonra yeniden taranır; maç günü ayrıca taranır ("Ready"). Kadro, ceza ve UEFA listesi bilgisi maç gününe doğru netleştiği için ön bilgi kesin sayılmaz.
 * - Kaynakta açıkça yazmayan oyuncu eklenmez; kesinleşmeyen her durum "Doubtful" (şüpheli) olarak yazılır.
 * - API-Football'un maça özel eksik listesi (/injuries: sarı / kırmızı kart cezası, sakatlık) prompt'a verilir ve sonuca eklenir (ApiFootballInjuries); web aramasında kaçan cezalar böylece eksik listesine girer. Önbellekteki rapor her okunuşta API'nin güncel listesiyle tamamlanır (SupplementAsync): arama günde bir yapılsa da sonradan açıklanan ceza görünür.
 * - Türk basınının maç önü haberlerindeki eksikler de aynı şekilde eklenir (AbsenceNews). API'de bu maçın listesi yoksa takımın son lig maçındaki sakatlar şüpheli olarak eklenir (ApiFootballInjuries.Carried).
 * - Basında muhtemel 11'i bulunamayan takıma son 3 maçının resmi 11'lerinden, kesin eksikler çıkarılarak muhtemel 11 oluşturulur (RecentLineups).
 * - Sonuç Absences:CacheMinutes kadar önbellekte kalır; başarısız deneme 15 dk önbelleğe alınır (ücretli aramayı tekrarlamamak için).
 * - Fail-open: kapalı, anahtar yok, ücretsiz katman (400), kota veya geçersiz cevap => "Unavailable"; tahmin akışı durmaz.
 * - Her gerçek arama (önbellekten gelmeyen) AI kullanım raporuna (ai_usages, Purpose=Absences) token ve sorgu sayısıyla yazılır.
 * - Absences:MonthlySearchLimit: bu ayki sorgu sayısı sınıra ulaştıysa arama yapılmaz ("Unavailable"), ay başında açılır.
 * - Kaynaklar: Google'ın döndürdüğü arama kaynakları (groundingChunks); Gemini bazen bunları göndermediği için yoksa modelin cevabına yazdığı adresler açılabilir olduğu denetlenerek kullanılır (ISourceLinkChecker).
 * - Hakem: aynı aramada (ek maliyet yok) atanan hakem ve kart eğilimi istenir. API-Football hakemi biliyorsa (MatchSummary.Referee) ad oradan verilir ve ekranda o ad gösterilir; modelin bulduğu hakem farklı kişiyse istatistikleri kullanılmaz.
 *   Hakem bulunamazsa Referee null'dır; makul aralık dışındaki sayılar atılır. Hakem kısmı ayrıştırılamazsa eksik oyuncu listesi yine kullanılır.
 * - Form: aynı aramada yalnızca son 5 maç ve önceki maç istenir (API-Football'un verisi yoksa yedek; ForecastService API'den gelenle değiştirir). Lig sırası ve iç saha / deplasman ortalamaları API-Football puan durumundan gelir (StandingsForm); xG ve PPDA kaldırıldı. Hiç verisi olmayan takım listeye girmez. Ayrıştırılamazsa form boş kalır, eksik oyuncu ve hakem bilgisi yine kullanılır.
 * - Dinlenme: aynı aramada her takımın bir önceki resmi maçının tarihi ve turnuvası istenir (ek maliyet yok). Gün farkı modele bırakılmaz, prompt hazırlanırken kodda hesaplanır; maçtan sonraki veya 30 günden eski tarih atılır.
 * - Kadro: arama öncesi iki takımın kadrosu (API-Football /players/squads, takım başına haftada bir istek) prompt'a "id: ad" listesi olarak eklenir; model eksik oyuncu için playerId döndürür. Id kadroda yoksa isimle eşlenir (SquadMatcher). Eşleşen oyuncuya mevki, numara ve fotoğraf eklenir. Kadro alınamazsa (takım id'si yok, kota, hata) liste eskisi gibi yalnızca adla döner (fail-open).
 * - Muhtemel 11: aynı aramada basının muhtemel 11'leri istenir (ek arama yok). Tam 11 farklı oyuncu yoksa o takım atılır; oyuncular kadroyla (SquadMatcher) eşlenip numara/mevki/fotoğraf eklenir. Resmi 11 ayrıca API-Football'dan gelir.
 *   Takımdan ayrılan oyuncu eski muhtemel 11'lerde ve API kadrosunda (haftalık önbellek, API gecikmesi) kalabildiği için prompt, oyuncunun hâlâ takımda olduğunun doğrulanmasını ister; kadrodaki eşleşme bunu kanıtlamaz.
 * - Yapay zeka skorları: Süper Lig, Türkiye Kupası ve Türk takımının Avrupa maçında aynı aramada basının yayımladığı ChatGPT, Gemini, Claude ve Grok skorları da istenir (Absences:PublishedScores). Haber sayfasında bulunamayan skor atılır (PublishedScores).
 * - Penaltılar: seçili kaynak atılan penaltıyı vermiyorsa (Bzzoiro) aynı aramada iki takımın sezonluk penaltıları ve penaltıcısı da istenir (PenaltyResearch).
 */
/// <summary>
/// Maçın eksik oyuncularını, hakemini, formunu ve muhtemel 11'lerini Gemini'nin Google aramasıyla tek istekte araştırır.
/// </summary>
/// <param name="http">Gemini istemcisi (adres ve anahtar DI kaydında verilir).</param>
/// <param name="cache">Sonuç ve başarısız deneme önbelleği.</param>
/// <param name="aiOptions">Gemini ayarları (model, anahtar).</param>
/// <param name="absenceOptions">Araştırma ayarları (açık / kapalı, ön bilgi günleri, önbellek süreleri, aylık sorgu sınırı).</param>
/// <param name="usageStore">AI kullanım kaydı (token ve sorgu sayısı).</param>
/// <param name="linkChecker">Modelin yazdığı kaynak adreslerinin açılabilir olduğunu denetler.</param>
/// <param name="squads">Takım kadroları (API-Football /players/squads); oyuncu eşleştirmesi için.</param>
/// <param name="logger">Günlükleyici.</param>
/// <param name="clock">Saat sağlayıcı; verilmezse sistem saati (testlerde doğrudan oluşturma için).</param>
/// <param name="publishedScores">Haberlerdeki yapay zeka skorlarını doğrular; verilmezse skorlar aranmaz.</param>
/// <param name="news">Maç önü haberlerindeki eksikler</param>
public sealed class GeminiAbsenceResearcher(
    HttpClient http,
    IRedisCacheService cache,
    IOptions<AiOptions> aiOptions,
    IOptions<AbsencesOptions> absenceOptions,
    IAiUsageStore usageStore,
    ISourceLinkChecker linkChecker,
    IOddsProvider squads,
    ILogger<GeminiAbsenceResearcher> logger,
    TimeProvider? clock = null,
    IPublishedScoreChecker? publishedScores = null,
    AbsenceNews? news = null) : IAbsenceResearcher
{
    /// <summary>
    /// Saat tek yerden (DI: TimeProvider.System); testlerde doğrudan oluşturulursa sistem saati.
    /// </summary>
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private const int MaxPlayersPerTeam = 20;

    /// <summary>
    /// Basında muhtemel 11 yoksa yedek 11 için bakılan son maç sayısı (RecentLineups).
    /// </summary>
    private const int RecentLineupMatches = 3;

    /*
     * Yedek muhtemel 11 için en fazla bu kadar son maça bakılır: alt liglerde ve kupada API-Football her maçın 11'ini vermez (ya da eksik verir). Yalnızca son 3 maça bakılınca 11'i olmayan maçlar yüzünden takımın hiç muhtemel 11'i çıkmıyordu.
     * Bitmiş maçın 11'i uzun önbelleklenir; ek istek takım başına bir kez yapılır.
     */
    private const int RecentLineupScan = 6;
    private const int MaxSources = 5;

    /// <summary>
    /// Yapay zeka skorlarının haberi çıkan ligler (Süper Lig, Türkiye Kupası) ve Avrupa kupaları; Avrupa maçında takımlardan biri Türkiye'den olmalıdır.
    /// </summary>
    private static readonly HashSet<int> ScoreNewsLeagues = [203, 206];
    private static readonly HashSet<int> EuropeanCups = [2, 3, 848];
    private const string Turkey = "Turkey";
    // Son lig maçı bundan eskiyse sakat listesi taşınmaz (devre arası, milli ara).
    private const int CarriedDays = 21;

    /// <summary>
    /// Prompt'a eklenen kadro sınırı (takım başına); token maliyetini sınırlar.
    /// </summary>
    private const int MaxSquadInPrompt = 40;
    private static readonly TimeSpan FailureCacheTtl = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Model sayıları bazen tırnak içinde yazar ("4.8"); bunlar da okunur.
    /// </summary>
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    public const string SystemPrompt = """
        Sen bir futbol veri asistanısın. Google araması yaparak verilen maçta iki takımın OYNAYAMAYACAK veya
        oynaması ŞÜPHELİ oyuncularını, maçın HAKEMİNİ, iki takımın güncel FORMUNU ve MUHTEMEL 11'lerini bul.

        Kaynaklar: resmi açıklamalar (kulüp, lig/federasyon, UEFA), teknik direktörün maç öncesi basın toplantısı ve
        güvenilir spor haberleri. Muhtemel 11, hakem ve yayın için son 7 günün haberlerini kullan.
        Daha önce açıklanmış ama süren sakatlık ve cezaları da yaz (ör. haftalar önce ameliyat olan, dönüşü maçtan sonraya
        kalan, son maçlarda bu yüzden oynamayan oyuncu). Sonradan iyileşip maç kadrosuna giren oyuncuyu yazma.

        Durumlar:
        - Suspended: cezalı (kırmızı kart, sarı kart birikimi, disiplin cezası).
        - NotInSquad: kadroda yok (UEFA/turnuva listesine yazılmamış, kontenjan dışı, teknik karar, kamp kadrosuna alınmamış).
          UEFA listesi gibi turnuvaya özel durumları yalnızca bu maçın turnuvası için geçerliyse yaz.
        - Injured: sakat veya hasta ve bu maçta oynamayacağı açıkça belirtilmiş.
        - Doubtful: yetişme ihtimali var, durumu maç günü netleşecek ya da kaynaklar çelişiyor.

        Kurallar:
        - Kesin olmayan her durumu Doubtful yaz.
        - Kaynakta açıkça geçmeyen hiçbir oyuncuyu ekleme, isim uydurma. Bulamazsan boş liste döndür.
        - team alanına SADECE kullanıcı mesajındaki iki takım adından birini birebir yaz.
        - Kullanıcı mesajında takım kadrosu ("id: ad") verildiyse eksik oyuncunun playerId alanına kadrodaki id'yi yaz;
          oyuncu listede yoksa veya emin değilsen playerId null. player alanına oyuncunun bilinen tam adını yaz.
        - reason: kısa Türkçe neden (ör. "Diz sakatlığı", "Sarı kart cezası", "UEFA listesinde yok").
          reasonEn: aynı nedenin İngilizcesi.
        - sources: bilgiyi aldığın sayfaların tam adresleri (en fazla 5; kulüp, federasyon, UEFA veya haber sitesi).
          Yalnızca aramada gerçekten gördüğün adresleri yaz; adres uydurma. title: sitenin adı.
        - Cevabın SADECE geçerli JSON olsun; açıklama, markdown veya kod bloğu ekleme.

        Hakem:
        - Bu maça resmi olarak atanan orta hakemi bul (federasyon / UEFA atama duyurusu). Kullanıcı mesajında hakem adı
          verildiyse o kişiyi ara. Atama açıklanmadıysa veya emin değilsen "referee": null yaz; tahmin etme.
        - Hakemin bu sezonki (tüm organizasyonlar) maç başına sarı kart, kırmızı kart, penaltı ve faul ortalamalarını bul;
          bu sezon çok az maçı varsa geçen sezonu kullan. matches: ortalamaların dayandığı maç sayısı.
          Bulamadığın her sayıyı null yaz; sayı uydurma. Sayıları JSON sayısı olarak yaz (ör. 4.8).
        - style: hakemin tarzı, 1 cümle Türkçe (kart eşiği, oyunu akıtıp akıtmadığı, sert müdahalelere tutumu);
          styleEn: aynı cümlenin İngilizcesi. Kaynaklarda tarz bilgisi yoksa ikisini de null yaz.
        - var / avar: bu maça atanan VAR ve AVAR (yardımcı VAR) hakemlerinin adı. Orta hakemle aynı atama duyurusunda yer
          alır (Türkiye: TFF'nin haftalık hakem atamaları; spor basını "VAR'da ... görev yapacak" diye yazar). Açıklanmadıysa
          veya emin değilsen null yaz; tahmin etme.
        - country: hakemin bağlı olduğu ülke / federasyon, İngilizce ülke adıyla (ör. "Turkey", "Netherlands", "England").
          Bilmiyorsan null yaz; ligin ülkesinden tahmin etme (yabancı hakem atanmış olabilir).
        - Hakem bilgisinin kaynaklarını da sources listesine ekle.

        Yayın:
        - broadcast: bu maçı Türkiye'de canlı yayınlayan TV kanalı veya platform, kanal numarasıyla (ör. "beIN SPORTS 1",
          "TRT Spor", "Exxen", "S Sport Plus"). Yalnızca yayın programında, kulüp / lig duyurusunda veya spor basınında bu maç
          için açıkça geçiyorsa yaz; ligin genel yayıncısından tahmin etme. Emin değilsen null.
          Kanal numarasını yaz ("beIN SPORTS 2", "beIN SPORTS MAX 1"); numarayı bulamadıysan yalnızca marka yazılabilir
          ("beIN SPORTS"). Birden fazla kanal varsa virgülle ayır ("TRT Spor, beIN SPORTS MAX 1").
          Yalnızca Türkiye'deki yayıncı: maçın kendi ülkesindeki kanal (ör. Hollanda'da ESPN, İngiltere'de Sky Sports)
          Türkiye yayıncısı değildir; Türkiye'deki yayıncıyı bulamadıysan null yaz. Tek bir metin yaz (liste değil).

        İlgi:
        - globalInterest: bu maçın DÜNYA GENELİNDEKİ ilgisi, 0-100 arası tam sayı. Takımların küresel taraftar kitlesini,
          derbi / rekabet geçmişini, maçın önemini (final, eleme, zirve veya küme düşme yarışı) ve ligin / turnuvanın
          izlenirliğini birlikte değerlendir. Büyük bir kulübün zayıf rakiple sıradan maçı orta puan alır; küçük kulüplerin
          derbisi veya finali yüksek puan alabilir. Ölçek:
          90-100 dünya çapında olay (Dünya Kupası / Şampiyonlar Ligi finali, El Clásico);
          75-89 büyük derbi, kupa finali, büyük liglerde zirve maçı (ör. Kuzey Londra derbisi, Copa do Brasil finali);
          55-74 büyük liglerde büyük kulüplerin maçları ve bilinen derbiler;
          35-54 büyük liglerde sıradan maçlar, diğer liglerin önemli maçları;
          0-34 alt ligler ve yerel ilgi gören maçlar.

        Seyirci:
        - closedDoors: maç seyircisiz oynanacaksa (federasyon / UEFA cezası, güvenlik kararı) true. Yalnızca bu maç için açıkça
          duyurulduysa true yaz; yalnızca deplasman seyircisi alınmıyorsa ya da emin değilsen null.

        Form (iki takım için ayrı ayrı; bu sezon, maç gününe kadar oynanmış maçlar):
        - last5: son 5 resmi maçın sonucu, EN YENİ ÖNCE, W (galibiyet), D (beraberlik), L (yenilgi) harfleriyle (ör. "WWDLW").
        - lastMatchDate: takımın BU MAÇTAN HEMEN ÖNCEKİ resmi maçının tarihi, "yyyy-MM-dd" (lig, kupa, Avrupa kupaları
          dahil; hazırlık maçları hariç). Bu maçtan önce oynanacak, fikstürde planlı bir maçı varsa onun tarihini yaz. lastMatchCompetition: o maçın turnuvası (ör. "UEFA Avrupa Ligi", "Türkiye Kupası").
          Emin değilsen ikisini de null yaz.
        - Bulamadığın her alanı null yaz; sayı veya sonuç uydurma. team alanına iki takım adından birini birebir yaz.
        - Form bilgisinin kaynaklarını da sources listesine ekle.

        Muhtemel 11 (iki takım için ayrı ayrı):
        - Resmi ilk 11 açıklandıysa onu, açıklanmadıysa güvenilir basının (maç önü haberleri, teknik direktör açıklaması,
          Sofascore/FotMob muhtemel kadro) muhtemel 11'ini yaz. Tam 11 oyuncu, kaleciden başlayarak.
        - formation: diziliş (ör. "4-2-3-1"); bilinmiyorsa null. Eksik/cezalı listesindeki oyuncuyu 11'e koyma.
        - Her oyuncunun maç günü hâlâ o takımın oyuncusu olduğunu doğrula: transfer olan, sözleşmesi feshedilen, kiralık
          gönderilen ya da takımdan ayrılan oyuncuyu (eski bir muhtemel 11'de geçse bile) yazma. Mesajdaki kadro listesi
          birkaç gün eski olabilir; ayrılan oyuncu orada görünebilir, ona güvenme. Yerine kimin oynayacağından emin değilsen
          o takımı listeye ekleme.
        - Bulamadığın takımı listeye ekleme; oyuncu uydurma. team alanına iki takım adından birini birebir yaz.

        JSON şeması:
        { "players": [ { "team": "...", "player": "...", "playerId": 123, "status": "Suspended|NotInSquad|Injured|Doubtful", "reason": "...", "reasonEn": "..." } ],
          "referee": { "name": "...", "matches": 12, "yellowPerMatch": 4.8, "redPerMatch": 0.2, "penaltiesPerMatch": 0.3,
                       "foulsPerMatch": 27.5, "style": "...", "styleEn": "...", "var": "...", "avar": "...", "country": "Turkey" },
          "form": [ { "team": "...", "last5": "WWDLW", "lastMatchDate": "2026-01-15", "lastMatchCompetition": "..." } ],
          "lineups": [ { "team": "...", "formation": "4-2-3-1", "players": [ "Kaleci", "...", "... (11 ad)" ] } ],
          "broadcast": "beIN SPORTS 1",
          "globalInterest": 80,
          "closedDoors": null,
          "sources": [ { "title": "...", "url": "https://..." } ] }
        Hakem bulunamazsa: "referee": null. Yayıncı bulunamazsa: "broadcast": null
        """;

    public async Task<AbsenceReport> GetAsync(MatchSummary match, CancellationToken cancellationToken)
    {
        var opt = absenceOptions.Value;
        var gemini = aiOptions.Value.Gemini;
        if (!opt.Enabled || string.IsNullOrWhiteSpace(gemini.ApiKey))
            return AbsenceReport.UnavailableReport();

        // Konteyner saati İstanbul (TZ); maç günü yerel takvim gününe göre belirlenir.
        var matchDay = match.Kickoff.ToLocalTime().Date;
        // Maç günü bir saat önce başlar (MatchDay.Lead): 23:45 gece işi ertesi günün maçları için maç günü araması yapar.
        var daysAhead = (matchDay - _clock.GetLocalNow().DateTime.Add(MatchDay.Lead).Date).Days;
        if (daysAhead > 0 && daysAhead > opt.PreliminaryDaysAhead)
            return AbsenceReport.PendingReport();

        // Ön bilgi maç günü taramasından ayrı anahtarda tutulur: maç günü ilk istekte liste yeniden taranır.
        var preliminary = daysAhead > 0;
        var key = preliminary ? CacheKeys.AbsencesPreliminary(match.Id) : MatchDayCacheKey(match.Id);
        var cached = await cache.GetAsync<AbsenceReport>(key);
        if (cached is not null)
            return await SupplementAsync(match, cached, cancellationToken);

        if (await MonthlyLimitReachedAsync(opt, cancellationToken))
        {
            // Sınır dolu: her istekte DB'ye sorulmasın diye kısa süre önbelleğe alınır (başarısızlıkla aynı süre).
            var limited = AbsenceReport.UnavailableReport();
            await cache.SetAsync(key, limited, FailureCacheTtl);

            return limited;
        }

        var model = string.IsNullOrWhiteSpace(opt.Model) ? gemini.Model : opt.Model;
        var usage = new SearchUsage();
        var started = Stopwatch.GetTimestamp();
        AbsenceReport report;
        TimeSpan ttl;
        try
        {
            // VAR/AVAR yalnızca bu aramada aranır; bulunamazsa ayrıca aranmaz (maç öncesi yenileme aramayı tekrarlamaz).
            report = await SearchAsync(match, model, usage, preliminary ? daysAhead : 0, cancellationToken);
            if (preliminary && report.State == AbsenceReport.Ready)
                report = report with { State = AbsenceReport.Preliminary };

            ttl = preliminary
                ? PreliminaryTtl(matchDay - _clock.GetLocalNow().DateTime, opt)
                : TimeSpan.FromMinutes(Math.Max(1, opt.CacheMinutes));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Absences for fixture {FixtureId} could not be researched; forecasting without them.", match.Id);
            report = AbsenceReport.UnavailableReport();
            ttl = FailureCacheTtl;
        }

        await RecordUsageAsync(match.Id, model, usage, Stopwatch.GetElapsedTime(started));
        await cache.SetAsync(key, report, ttl);

        return report;
    }

    /// <summary>
    /// Maç günü raporunun önbellek anahtarı; maç öncesi yenileme (PreMatchRefreshJob) yeniden tarama için siler.
    /// </summary>
    /// <param name="fixtureId">Maç kimliği</param>
    /// <returns>Önbellek anahtarı</returns>
    public static string MatchDayCacheKey(int fixtureId) => CacheKeys.AbsencesMatchDay(fixtureId);

    /// <summary>
    /// Ön bilginin önbellek süresi: PreliminaryCacheHours, en geç maç gününün başına (00:00) kadar; en az 1 dk.
    /// </summary>
    /// <param name="untilMatchDay">Maç gününün başına kalan süre</param>
    /// <param name="opt">Eksik oyuncu seçenekleri</param>
    /// <returns>Önbellek süresi</returns>
    public static TimeSpan PreliminaryTtl(TimeSpan untilMatchDay, AbsencesOptions opt)
    {
        var ttl = TimeSpan.FromHours(Math.Max(1, opt.PreliminaryCacheHours));
        if (untilMatchDay < ttl)
            ttl = untilMatchDay;

        return ttl < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : ttl;
    }

    /// <summary>
    /// Bu ayki Google arama sayısı Absences:MonthlySearchLimit'e ulaştı mı.
    /// Sayaç okunamazsa (DB hatası) arama engellenmez: maliyet koruması, özelliği tamamen durdurmamalı.
    /// </summary>
    /// <param name="opt">Eksik oyuncu seçenekleri</param>
    /// <param name="cancellationToken">İptal tokenı</param>
    /// <returns>Bu ayki arama sınırı dolmuşsa true</returns>
    private async Task<bool> MonthlyLimitReachedAsync(AbsencesOptions opt, CancellationToken cancellationToken)
    {
        if (opt.MonthlySearchLimit <= 0)
            return false;

        try
        {
            var used = await usageStore.SearchQueriesThisMonthAsync(cancellationToken);
            if (used < opt.MonthlySearchLimit)
                return false;

            logger.LogWarning("Absence search skipped: monthly Google search limit reached ({Used}/{Limit}). Absences:MonthlySearchLimit",
                used, opt.MonthlySearchLimit);

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Monthly search count could not be read; searching anyway.");

            return false;
        }
    }

    /// <summary>
    /// Aramanın kullanımını AI kullanım raporuna yazar.
    /// Gemini cevap verdiyse (cevap sonradan ayrıştırılamasa bile token ve arama faturalanır) başarılı sayılır.
    /// Fail-open ve CancellationToken.None: kayıt yazılamasa da, istemci bağlantıyı kapatsa da rapor dönülür.
    /// </summary>
    /// <param name="fixtureId">Maç kimliği</param>
    /// <param name="model">Model adı</param>
    /// <param name="usage">Arama kullanımı</param>
    /// <param name="duration">Süre</param>
    private async Task RecordUsageAsync(int fixtureId, string model, SearchUsage usage, TimeSpan duration)
    {
        try
        {
            var completion = usage.Completion;
            await usageStore.RecordSearchAsync(fixtureId, model, completion, completion is null ? 0 : usage.SearchQueries,
                usage.FailedStatusCode, duration, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Absence search usage for fixture {FixtureId} could not be recorded.", fixtureId);
        }
    }

    /// <summary>
    /// SearchAsync'in faturalanan kısmı; exception olsa da GetAsync kaydedebilsin diye ayrı tutulur.
    /// </summary>
    private sealed class SearchUsage
    {
        public AiCompletion? Completion { get; set; }
        public int SearchQueries { get; set; }
        public int? FailedStatusCode { get; set; }
    }

    /// <summary>
    /// Kadroyu yükler, Gemini'ye Google aramalı tek istek atar ve cevabı rapora çevirir.
    /// daysAhead > 0 ise maç günü değildir (ön bilgi); model bunu bilir, kesinleşmeyen durumları Doubtful yazar.
    /// </summary>
    /// <param name="match">Maç özet bilgisi</param>
    /// <param name="model">Gemini model adı</param>
    /// <param name="usage">Faturalanan arama kullanımı</param>
    /// <param name="daysAhead">Maç gününe kaç gün kaldı; 0 ise maç günü</param>
    /// <param name="cancellationToken">İptal tokenı</param>
    /// <returns>Eksik oyuncu raporu</returns>
    private async Task<AbsenceReport> SearchAsync(MatchSummary match, string model, SearchUsage usage, int daysAhead, CancellationToken cancellationToken)
    {
        var tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
        var teamSquads = await LoadSquadsAsync(match, cancellationToken);
        var known = await KnownAsync(match, teamSquads, cancellationToken);
        var scoreNews = await HasScoreNewsAsync(match, cancellationToken);
        var unknownPenalties = await UnknownPenaltiesAsync(match, cancellationToken);
        var user = $"""
            Maç: {match.HomeTeam} (ev) - {match.AwayTeam} (deplasman)
            Turnuva: {match.League} ({match.Country})
            Tarih: {match.Kickoff.ToLocalTime().ToString("dd MMMM yyyy HH:mm", tr)}
            Takım adları (team alanına birebir bunlardan birini yaz): "{match.HomeTeam}", "{match.AwayTeam}"
            {(match.Referee is null
                ? "Hakem: henüz bilinmiyor; resmi atama açıklandıysa bul, açıklanmadıysa referee alanını null yaz."
                : $"Hakem (resmi atama): {match.Referee}. Bu hakemin istatistiklerini ve tarzını ara.")}
            {(daysAhead > 0
                ? $"Not: Bugün maç günü değil, maça {daysAhead} gün var. Bugüne kadar açıklanmış ceza ve sakatlıkları yaz; maç gününe kadar netleşmeyecek durumları Doubtful yaz."
                : "")}
            {SquadPrompt(teamSquads)}
            {ApiFootballInjuries.Prompt(known.Merge([]))}
            {(scoreNews ? PublishedScores.Prompt(match) : "")}
            {PenaltyResearch.Prompt(unknownPenalties)}
            """;

        var (candidate, text) = await GenerateWithSearchAsync(model, SystemPrompt, user, usage, cancellationToken);

        var parsed = ParseResponse(text);
        var players = known.Merge(ParsePlayers(parsed, match, teamSquads));
        var sources = ParseSources(candidate);
        if (sources.Count == 0)
            sources = await linkChecker.FilterReachableAsync(ModelSources(parsed), cancellationToken);

        var aiScores = scoreNews && publishedScores is not null
            ? await publishedScores.VerifyAsync(match, PublishedScores.Claims(parsed.AiScores), SearchPages(candidate), cancellationToken)
            : [];
        var penalties = unknownPenalties.Count > 0 ? PenaltyResearch.Parse(parsed.Penalties, t => ResolveTeam(t, match)) : [];
        var lineups = await WithRecentLineupsAsync(match, ParseLineupsSafe(parsed, match, teamSquads, players), players, cancellationToken);

        return new AbsenceReport(AbsenceReport.Ready, players, WithNews(sources, known.News), _clock.GetLocalNow(), ParseRefereeSafe(parsed, match),
            ParseFormSafe(parsed, match), lineups, Broadcaster(parsed.Broadcast), Interest(parsed.GlobalInterest), Closed(parsed.ClosedDoors),
            aiScores.Count > 0 ? aiScores : null, penalties.Count > 0 ? penalties : null);
    }

    // Oyuncu istatistiğinde penaltı golü olmayan takımlar. İstatistik önbelleklidir (tahmin de okur); alınamazsa penaltı sorulmaz.
    private async Task<IReadOnlyList<string>> UnknownPenaltiesAsync(MatchSummary match, CancellationToken cancellationToken)
    {
        if (match.Season is not { } season)
            return [];

        var teams = new List<string>();
        try
        {
            foreach (var (team, id) in new[] { (match.HomeTeam, match.HomeTeamId), (match.AwayTeam, match.AwayTeamId) })
                if (id is { } teamId && !PenaltyResearch.IsKnown(await squads.GetPlayerSeasonStatsAsync(teamId, season, cancellationToken) ?? []))
                    teams.Add(team);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Player stats for fixture {FixtureId} could not be loaded; penalties are not searched.", match.Id);

            return [];
        }

        return teams;
    }

    // Yapay zeka skorlarının haberi çıkan maç mı; son maçlar önbelleklidir, alınamazsa skor aranmaz.
    private async Task<bool> HasScoreNewsAsync(MatchSummary match, CancellationToken cancellationToken)
    {
        if (!absenceOptions.Value.PublishedScores || publishedScores is null || match.LeagueId is not { } league)
            return false;

        return ScoreNewsLeagues.Contains(league) || (EuropeanCups.Contains(league) && await HasTurkishTeamAsync(match, cancellationToken));
    }

    // Türk basınının maç önü haberi yazdığı maç mı: Türkiye'deki maçlar ve Türk takımının Avrupa maçı.
    private async Task<bool> HasMatchNewsAsync(MatchSummary match, CancellationToken cancellationToken) =>
        match.Country == Turkey || (match.LeagueId is { } league && (ScoreNewsLeagues.Contains(league) || (EuropeanCups.Contains(league) && await HasTurkishTeamAsync(match, cancellationToken))));

    // Son maçlar önbelleklidir; alınamazsa Türk takımı yok sayılır.
    private async Task<bool> HasTurkishTeamAsync(MatchSummary match, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var id in new[] { match.HomeTeamId, match.AwayTeamId }.OfType<int>())
            {
                if (RecentForm.PlaysInTurkey(await squads.GetRecentMatchesAsync(id, cancellationToken) ?? [], match.Kickoff))
                    return true;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Recent matches for fixture {FixtureId} could not be loaded; Turkish news is not searched.", match.Id);
        }

        return false;
    }

    /// <summary>
    /// Önbellekteki rapora API-Football'un güncel eksik listesini, maç önü haberlerindeki eksikleri ve yedek muhtemel 11'i ekler.
    /// Arama günde bir yapılır (ücretli); kulüplerin sonradan açıkladığı ceza ve sakatlıklar böylece yeniden analizde ve maç öncesinde de görünür.
    /// API ve kadro istekleri önbellekli olduğu için ucuzdur; hata olursa rapor olduğu gibi döner (fail-open).
    /// Yeni bir kesin eksiği içeren muhtemel 11 atılır, yerine son maçlardan 11 kurulur (RecentLineups).
    /// </summary>
    /// <param name="match">Maç özet bilgisi</param>
    /// <param name="report">Önbellekteki rapor</param>
    /// <param name="cancellationToken">İptal tokenı</param>
    /// <returns>Tamamlanmış rapor; arama yapılmamış (Pending / Unavailable) raporda değişiklik yok</returns>
    private async Task<AbsenceReport> SupplementAsync(MatchSummary match, AbsenceReport report, CancellationToken cancellationToken)
    {
        if (report.State is not (AbsenceReport.Ready or AbsenceReport.Preliminary))
            return report;

        try
        {
            var known = await KnownAsync(match, await LoadSquadsAsync(match, cancellationToken), cancellationToken);
            var players = known.Merge(report.Players);
            var lineups = (report.Lineups ?? []).Where(l => !RecentLineups.IncludesRuledOut(l, players)).ToList();

            return report with { Players = players, Sources = WithNews(report.Sources, known.News), Lineups = await WithRecentLineupsAsync(match, lineups, players, cancellationToken) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Absences for fixture {FixtureId} could not be supplemented; using the cached report.", match.Id);

            return report;
        }
    }

    /// <summary>
    /// Araştırmadan bağımsız bilinen eksikler.
    /// </summary>
    /// <param name="Api">API-Football'un bu maç için listesi.</param>
    /// <param name="News">Maç önü haberleri.</param>
    /// <param name="Carried">Son lig maçının sakatları (şüpheli).</param>
    private sealed record KnownAbsences(IReadOnlyList<TeamAbsence> Api, AbsenceNewsReport News, IReadOnlyList<TeamAbsence> Carried)
    {
        public IReadOnlyList<TeamAbsence> Merge(IReadOnlyList<TeamAbsence> researched) =>
            ApiFootballInjuries.Merge(ApiFootballInjuries.Merge(ApiFootballInjuries.Merge(researched, Api), News.Players, confirms: true), Carried);
    }

    private async Task<KnownAbsences> KnownAsync(MatchSummary match, IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> teamSquads, CancellationToken cancellationToken)
    {
        var injuries = await LoadInjuriesAsync(match, cancellationToken);
        var found = news is not null && await HasMatchNewsAsync(match, cancellationToken)
            ? await news.FindAsync(match, teamSquads, cancellationToken)
            : AbsenceNewsReport.Empty;
        var carried = new List<TeamAbsence>();
        if (injuries.Count == 0)
        {
            foreach (var id in new[] { match.HomeTeamId, match.AwayTeamId }.OfType<int>())
                carried.AddRange(await LoadCarriedAsync(match, id, teamSquads, cancellationToken));
        }

        return new KnownAbsences(ApiFootballInjuries.ToAbsences(injuries, match, teamSquads), found, carried);
    }

    // Takımın son lig maçındaki sakatlar (ApiFootballInjuries.Carried); istekler önbelleklidir, hata olursa boş.
    private async Task<IReadOnlyList<TeamAbsence>> LoadCarriedAsync(MatchSummary match, int teamId, IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> teamSquads,
        CancellationToken cancellationToken)
    {
        try
        {
            var recent = (await squads.GetRecentMatchesAsync(teamId, cancellationToken) ?? [])
                .Where(m => m.FixtureId > 0 && m.FixtureId != match.Id && m.Kickoff < match.Kickoff && m.Kickoff > match.Kickoff.AddDays(-CarriedDays))
                .OrderByDescending(m => m.Kickoff).ToList();
            var league = recent.FindIndex(m => m.IsLeague == true);
            if (league < 0)
                return [];

            var injuries = (await squads.GetInjuriesAsync(recent[league].FixtureId, cancellationToken) ?? []).Where(i => i.TeamId == teamId).ToList();
            if (injuries.Count == 0)
                return [];

            var team = teamId == match.HomeTeamId ? match.HomeTeam : match.AwayTeam;
            var since = new List<TeamLineup>();
            foreach (var m in recent.Take(league + 1))
                since.AddRange((await squads.GetFinishedLineupsAsync(m.FixtureId, cancellationToken) ?? []).Where(l => string.Equals(l.Team, team, StringComparison.OrdinalIgnoreCase)));

            return ApiFootballInjuries.Carried(injuries, since, match, teamSquads);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Injuries of team {TeamId} from its last league match could not be loaded.", teamId);

            return [];
        }
    }

    private static IReadOnlyList<AbsenceSource> WithNews(IReadOnlyList<AbsenceSource>? sources, AbsenceNewsReport found) =>
        (sources ?? []).Concat(found.Sources).DistinctBy(s => s.Url).ToList();

    /// <summary>
    /// Maça özel eksik listesi (API-Football /injuries); Gemini aramasını tamamlar (ApiFootballInjuries).
    /// Hata olursa boş liste (fail-open).
    /// </summary>
    /// <param name="match">Maç özet bilgisi</param>
    /// <param name="cancellationToken">İptal tokenı</param>
    /// <returns>API'deki eksik oyuncular</returns>
    private async Task<IReadOnlyList<FixtureInjury>> LoadInjuriesAsync(MatchSummary match, CancellationToken cancellationToken)
    {
        try
        {
            return await squads.GetInjuriesAsync(match.Id, cancellationToken) ?? [];
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Injuries for fixture {FixtureId} could not be loaded; using the search only.", match.Id);

            return [];
        }
    }

    /// <summary>
    /// Basında muhtemel 11'i bulunamayan takıma son maçlarının resmi 11'lerinden muhtemel 11 ekler (RecentLineups).
    /// Her muhtemel 11'e (basından ya da son maçlardan) son maçların maç kadrolarından muhtemel yedekler eklenir (RecentLineups.Bench).
    /// Takım numarası yoksa ya da veri alınamazsa o takım atlanır (fail-open).
    /// </summary>
    /// <param name="match">Maç özet bilgisi</param>
    /// <param name="lineups">Gemini'nin muhtemel 11'leri</param>
    /// <param name="players">Eksik oyuncular (kesin eksikler 11'e ve yedeklere alınmaz)</param>
    /// <param name="cancellationToken">İptal tokenı</param>
    /// <returns>Muhtemel 11'ler, ev sahibi önce</returns>
    private async Task<IReadOnlyList<TeamLineup>> WithRecentLineupsAsync(MatchSummary match, IReadOnlyList<TeamLineup> lineups,
        IReadOnlyList<TeamAbsence> players, CancellationToken cancellationToken)
    {
        var result = lineups.ToList();
        foreach (var (team, id) in new[] { (match.HomeTeam, match.HomeTeamId), (match.AwayTeam, match.AwayTeamId) })
        {
            var existing = result.FindIndex(l => l.Team == team);
            if (id is null || (existing >= 0 && result[existing] is not { Kind: TeamLineup.Probable, Substitutes: null }))
                continue;

            try
            {
                var recent = (await squads.GetRecentMatchesAsync(id.Value, cancellationToken))
                    .Where(m => m.FixtureId > 0 && m.Kickoff < match.Kickoff.AddMinutes(-30))
                    .OrderByDescending(m => m.Kickoff)
                    .Take(RecentLineupScan)
                    .ToList();

                // 11'i eksiksiz verilmiş son RecentLineupMatches maç (en yeni önce); 11'i olmayan ya da eksik maç atlanır.
                var xis = new List<TeamLineup>();
                foreach (var m in recent)
                {
                    if ((await squads.GetFinishedLineupsAsync(m.FixtureId, cancellationToken) ?? [])
                        .FirstOrDefault(l => string.Equals(l.Team, team, StringComparison.OrdinalIgnoreCase)) is { Players.Count: 11 } xi)
                        xis.Add(xi);

                    if (xis.Count == RecentLineupMatches)
                        break;
                }

                if (xis.Count == 0 && logger.IsEnabled(LogLevel.Information))
                    logger.LogInformation("No full starting XI in the last {Count} matches of team {TeamId}; no probable XI or bench.", recent.Count, id);

                var ruledOut = players.Where(a => a.Team == team && a.Status != TeamAbsence.Doubtful).ToList();
                var probable = existing >= 0 ? result[existing] : RecentLineups.Build(team, xis, ruledOut);
                if (probable is null)
                {
                    if (xis.Count > 0 && logger.IsEnabled(LogLevel.Information))
                        logger.LogInformation("Probable XI of team {TeamId} not built: a ruled-out starter has no replacement in the same position.", id);

                    continue;
                }

                var bench = RecentLineups.Bench(probable, xis, ruledOut);
                probable = probable with { Substitutes = bench.Count > 0 ? bench : null };
                if (existing >= 0)
                    result[existing] = probable;
                else
                    result.Add(probable);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Recent line-ups for team {TeamId} could not be loaded; no probable XI or bench.", id);
            }
        }

        return result.OrderBy(l => l.Team == match.HomeTeam ? 0 : 1).ToList();
    }

    /// <summary>
    /// İki takımın kadrosu (takım adı =&gt; kadro).
    /// Takım id'si yoksa o takım atlanır; hata olursa boş (fail-open).
    /// </summary>
    /// <param name="match">Maç özet bilgisi</param>
    /// <param name="cancellationToken">İptal tokenı</param>
    /// <returns>Takım kadroları</returns>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>>> LoadSquadsAsync(MatchSummary match, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, IReadOnlyList<SquadPlayer>>();
        foreach (var (team, id) in new[] { (match.HomeTeam, match.HomeTeamId), (match.AwayTeam, match.AwayTeamId) })
        {
            if (id is null || result.ContainsKey(team))
                continue;

            try
            {
                var squad = await squads.GetSquadAsync(id.Value, cancellationToken);
                if (squad is { Count: > 0 })
                    result[team] = squad;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Squad of team {TeamId} could not be loaded; absences of fixture {FixtureId} are listed by name only.", id, match.Id);
            }
        }

        return result;
    }

    /// <summary>
    /// Kullanıcı mesajına eklenen kadro bölümü: takım başına "id: ad" satırı.
    /// Kadro yoksa boş.
    /// </summary>
    /// <param name="teamSquads">Takım kadroları</param>
    /// <returns>Kadro promptu</returns>
    public static string SquadPrompt(IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> teamSquads)
    {
        if (teamSquads.Count == 0)
            return "";

        var sb = new StringBuilder("Kadrolar (eksik oyuncunun playerId alanı için; id: ad):");
        foreach (var (team, squad) in teamSquads)
            sb.Append('\n').Append(team).Append(": ")
                .Append(string.Join("; ", squad.Take(MaxSquadInPrompt).Select(p => $"{p.Id}: {p.Name}")));

        return sb.ToString();
    }

    /// <summary>
    /// Google Search açık tek Gemini çağrısı: aday (kopya; belge kapandıktan sonra da okunabilir) ve düşünce olmayan metin.
    /// Faturalanan kısım (token, arama sayısı) usage'a yazılır; HTTP hatasında exception fırlatır.
    /// </summary>
    /// <param name="model">Gemini model adı</param>
    /// <param name="system">Sistem mesajı</param>
    /// <param name="user">Kullanıcı mesajı</param>
    /// <param name="usage">Faturalanan arama kullanımı</param>
    /// <param name="cancellationToken">İptal tokenı</param>
    /// <returns>Üretim sonucu</returns>
    private async Task<(JsonElement Candidate, string Text)> GenerateWithSearchAsync(
        string model, string system, string user, SearchUsage usage, CancellationToken cancellationToken)
    {
        var body = new
        {
            systemInstruction = new { parts = new[] { new { text = system } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = user } } } },
            tools = new[] { new { google_search = new { } } },
            generationConfig = MatchForecast.Infrastructure.AI.Gemini.GeminiThinking.GenerationConfig(aiOptions.Value.MaxTokens, absenceOptions.Value.ThinkingLevel)
        };

        using var res = await http.PostAsJsonAsync($"models/{model}:generateContent", body, cancellationToken);
        var raw = await res.Content.ReadAsStringAsync(cancellationToken);
        if (!res.IsSuccessStatusCode)
        {
            usage.FailedStatusCode = (int)res.StatusCode;
            throw new InvalidOperationException($"Gemini search returned HTTP {(int)res.StatusCode}: {(raw.Length > 300 ? raw[..300] : raw)}");
        }

        using var doc = JsonDocument.Parse(raw);
        usage.Completion = ReadCompletion(doc.RootElement);
        var candidate = doc.RootElement.GetProperty("candidates")[0].Clone();
        usage.SearchQueries = CountSearchQueries(candidate);
        var text = candidate.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts)
            ? string.Concat(parts.EnumerateArray()
                .Where(p => p.TryGetProperty("text", out _)
                            && !(p.TryGetProperty("thought", out var t) && t.ValueKind == JsonValueKind.True))
                .Select(p => p.GetProperty("text").GetString()))
            : "";

        return (candidate, text);
    }

    private IReadOnlyList<TeamLineup> ParseLineupsSafe(RawResponse parsed, MatchSummary match,
        IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> teamSquads, IReadOnlyList<TeamAbsence> absences)
    {
        try
        {
            return ParseLineups(parsed.Lineups, match, teamSquads, absences);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            logger.LogWarning(ex, "Probable lineups for fixture {FixtureId} could not be parsed; ignored.", match.Id);

            return [];
        }
    }

    /// <summary>
    /// Model cevabındaki muhtemel 11'ler (ev sahibi önce); oyuncu adı metin ya da { "name": ... } olabilir.
    /// Tam 11 farklı ad yoksa takım atılır (eksik / uydurma liste göstermektense hiç göstermemek).
    /// Kesin eksik (cezalı, sakat, kadroda yok) olarak listelenen oyuncuyu içeren 11 de atılır: model kendi çıktısıyla çelişiyor demektir.
    /// Diziliş "4-2-3-1" biçiminde değilse ya da toplamı 10 değilse null.
    /// </summary>
    /// <param name="raw">Ham JSON elemanı</param>
    /// <param name="match">Maç özet bilgisi</param>
    /// <param name="teamSquads">Takım kadroları</param>
    /// <param name="absences">Eksik oyuncular</param>
    /// <returns>Muhtemel 11'ler</returns>
    public static IReadOnlyList<TeamLineup> ParseLineups(JsonElement? raw, MatchSummary match,
        IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> teamSquads, IReadOnlyList<TeamAbsence>? absences = null)
    {
        if (raw is not { ValueKind: JsonValueKind.Array } arr)
            return [];

        var result = new List<TeamLineup>();
        foreach (var e in arr.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
        {
            var team = ResolveTeam(e.TryGetProperty("team", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null, match);
            if (team is null || result.Any(l => l.Team == team) || !e.TryGetProperty("players", out var ps) || ps.ValueKind != JsonValueKind.Array)
                continue;

            var names = ps.EnumerateArray()
                .Select(p => p.ValueKind switch
                {
                    JsonValueKind.String => p.GetString(),
                    JsonValueKind.Object when p.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String => n.GetString(),
                    _ => null
                })
                .Select(n => n?.Trim())
                .Where(n => !string.IsNullOrEmpty(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (names.Count != 11)
                continue;

            var ruledOut = (absences ?? []).Where(a => a.Team == team && a.Status != TeamAbsence.Doubtful)
                .Select(a => Normalize(a.Player)).ToHashSet();
            if (names.Any(n => ruledOut.Contains(Normalize(n!))))
                continue;

            var squad = teamSquads.TryGetValue(team, out var sq) ? sq : [];
            var players = names.Select(n => SquadMatcher.Find(n!, null, squad) is { } p
                    ? new LineupPlayer(n!, p.Number, p.Position, p.Id, p.Photo)
                    : new LineupPlayer(n!))
                .ToList();
            var formation = e.TryGetProperty("formation", out var f) && f.ValueKind == JsonValueKind.String ? NormalizeFormation(f.GetString()) : null;
            result.Add(new TeamLineup(team, formation, players, TeamLineup.Probable));
        }

        return result.OrderBy(l => l.Team == match.HomeTeam ? 0 : 1).ToList();
    }

    /// <summary>
    /// Dizilişi "4-2-3-1" biçimine getirir (2-5 sayı, her biri 1-6, toplam 10); geçersizse null.
    /// </summary>
    /// <param name="s">Diziliş stringi</param>
    /// <returns>Normalize edilmiş diziliş ya da null</returns>
    public static string? NormalizeFormation(string? s)
    {
        var parts = s?.Trim().Split('-');
        if (parts is null || parts.Length is < 2 or > 5)
            return null;

        var nums = parts.Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).ToList();

        return nums.All(n => n is >= 1 and <= 6) && nums.Sum() == 10 ? string.Join('-', nums) : null;
    }

    private IReadOnlyList<TeamForm> ParseFormSafe(RawResponse parsed, MatchSummary match)
    {
        try
        {
            return ParseForm(parsed.Form, match);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            logger.LogWarning(ex, "Team form for fixture {FixtureId} could not be parsed; ignored.", match.Id);

            return [];
        }
    }

    /// <summary>
    /// Model cevabındaki form dizisini TeamForm listesine çevirir (ev sahibi önce).
    /// Tanınmayan takım ve hiç geçerli verisi olmayan takım atılır.
    /// last5 yalnızca W/D/L (Türkçe G/B/M de kabul edilir, çevrilir) ve en fazla 5 harf; aralık dışı sayı null.
    /// </summary>
    /// <param name="raw">Ham JSON elemanı</param>
    /// <param name="match">Maç özet bilgisi</param>
    /// <returns>TeamForm listesi</returns>
    public static IReadOnlyList<TeamForm> ParseForm(JsonElement? raw, MatchSummary match)
    {
        if (raw is not { ValueKind: JsonValueKind.Array } arr)
            return [];

        var matchDay = DateOnly.FromDateTime(match.Kickoff.ToLocalTime().DateTime);

        var items = arr.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.Object)
            .Select(e => e.Deserialize<RawForm>(JsonOpts))
            .Where(f => f is not null)
            .Select(f => (Team: ResolveTeam(f!.Team, match), f: f!))
            .Where(x => x.Team is not null)
            .Select(x =>
            {
                var lastMatch = ParseLastMatchDate(x.f.LastMatchDate, matchDay);
                var competition = x.f.LastMatchCompetition?.Trim();
                // Sıra ve iç saha / deplasman ortalamaları API-Football puan durumundan gelir (StandingsForm); burada boş.
                return new TeamForm(
                    x.Team!,
                    NormalizeLast5(x.f.Last5),
                    null, null, null, null,
                    lastMatch,
                    // Turnuva adı yalnızca geçerli tarihle birlikte anlamlı; aşırı uzun metin atılır.
                    lastMatch is not null && competition is { Length: > 0 and <= 60 } ? competition : null);
            })
            .Where(f => f.HasData)
            .DistinctBy(f => f.Team)
            .ToList();

        return items.OrderBy(f => f.Team == match.HomeTeam ? 0 : 1).ToList();
    }

    /// <summary>
    /// Önceki maçın tarihi: bu maçtan önce (aynı gün değil) ve en fazla 30 gün önce olmalı; değilse güvenilmez sayılır, null.
    /// </summary>
    /// <param name="s">Model cevabındaki lastMatchDate</param>
    /// <param name="matchDay">Maç günü</param>
    /// <returns>Geçerli tarih veya null</returns>
    private static DateOnly? ParseLastMatchDate(string? s, DateOnly matchDay) =>
        DateOnly.TryParseExact(s?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
        && d < matchDay && d >= matchDay.AddDays(-30)
            ? d
            : null;

    /// <summary>
    /// Son 5 maç dizisini W/D/L harflerine çevirir (Türkçe G/B/M de kabul edilir); bilinmeyen harf varsa null.
    /// </summary>
    /// <param name="s">Model cevabındaki last5</param>
    /// <returns>En fazla 5 harflik W/D/L dizisi veya null</returns>
    private static string? NormalizeLast5(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
            return null;

        var letters = new StringBuilder();
        foreach (var c in s.ToUpperInvariant())
        {
            var mapped = c switch
            {
                'W' or 'G' => 'W',
                'D' or 'B' => 'D',
                'L' or 'M' => 'L',
                ' ' or ',' or '-' or '/' => '\0',
                _ => '?'
            };

            if (mapped == '?')
                return null; // Bilinmeyen harf, sonuçlara güvenilmez

            if (mapped != '\0')
                letters.Append(mapped);
        }

        return letters.Length is >= 1 and <= 5 ? letters.ToString() : null;
    }

    private RefereeInfo? ParseRefereeSafe(RawResponse parsed, MatchSummary match)
    {
        try
        {
            return ParseReferee(parsed.Referee, match.Referee);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            logger.LogWarning(ex, "Referee info for fixture {FixtureId} could not be parsed; ignored.", match.Id);

            return match.Referee is null ? null : new RefereeInfo(match.Referee, null, null, null, null, null, null, null);
        }
    }

    /// <summary>
    /// Model cevabındaki hakem nesnesini RefereeInfo'ya çevirir; officialName (API-Football) varsa gösterilen ad odur.
    /// Modelin bulduğu ad farklı bir kişiyse (ortak soyad / ad parçası yok) istatistik ve tarz atılır, yalnızca ad kalır (yanlış kişinin sayıları gösterilmesin).
    /// Makul aralık dışındaki sayı null yapılır (ör. maç başı 30 sarı kart); ne ad ne istatistik varsa null.
    /// </summary>
    /// <param name="raw">Ham JSON elemanı</param>
    /// <param name="officialName">API-Football'dan gelen resmi hakem adı; yoksa null</param>
    /// <returns>RefereeInfo veya null</returns>
    public static RefereeInfo? ParseReferee(JsonElement? raw, string? officialName)
    {
        var obj = raw is { ValueKind: JsonValueKind.Object } r ? r.Deserialize<RawReferee>(JsonOpts) : null;
        var foundName = obj?.Name?.Trim();
        if (string.IsNullOrEmpty(foundName))
            foundName = null;

        var sameReferee = officialName is null || foundName is null || SamePerson(officialName, foundName);
        var name = officialName ?? foundName;
        if (name is null)
            return null;

        // Model başka bir hakem bulduysa onun istatistikleri ve VAR bilgisi de güvenilmez sayılır.
        if (obj is null || !sameReferee)
            return new RefereeInfo(name, null, null, null, null, null, null, null);

        var varName = OfficialName(obj.Var, name);
        var avarName = OfficialName(obj.Avar, name);
        if (avarName is not null && varName is not null && SamePerson(varName, avarName))
            avarName = null;

        var yellow = InRange(obj.YellowPerMatch, 0, 12);
        var style = LocalizedText.Of(obj.Style, obj.StyleEn);

        return new RefereeInfo(
            name,
            obj.Matches is >= 1 and <= 200 ? (int)Math.Round(obj.Matches.Value) : null,
            yellow,
            InRange(obj.RedPerMatch, 0, 3),
            InRange(obj.PenaltiesPerMatch, 0, 3),
            InRange(obj.FoulsPerMatch, 5, 60),
            style.Tr.Length == 0 ? null : style,
            RefereeInfo.StrictnessFor(yellow),
            varName,
            avarName,
            Country: CountryCodes.FromName(obj.Country));
    }

    /// <summary>
    /// VAR/AVAR adı: makul uzunlukta, harf içeren ve orta hakemle aynı kişi olmayan bir ad; değilse null.
    /// </summary>
    /// <param name="value">Model cevabındaki VAR/AVAR adı</param>
    /// <param name="referee">Orta hakemin adı</param>
    /// <returns>Geçerli ad veya null</returns>
    private static string? OfficialName(string? value, string referee)
    {
        var s = value?.Trim();
        if (string.IsNullOrEmpty(s) || s.Length > 60 || !s.Any(char.IsLetter) || s.Any(char.IsDigit))
            return null;

        if (s.Equals("null", StringComparison.OrdinalIgnoreCase) || SamePerson(s, referee))
            return null;

        return s;
    }

    private static double? InRange(double? v, double min, double max) =>
        v is { } x && double.IsFinite(x) && x >= min && x <= max ? Math.Round(x, 2) : null;

    /// <summary>
    /// "Halil Umut Meler" ~ "H. U. Meler" ~ "Meler": aksan ve büyük / küçük harf yok sayılır, 3+ harfli ortak parça yeterli.
    /// </summary>
    /// <param name="a">Birinci ad</param>
    /// <param name="b">İkinci ad</param>
    /// <returns>Aynı kişi görünüyorsa true</returns>
    internal static bool SamePerson(string a, string b)
    {
        static HashSet<string> Tokens(string s) => Normalize(s)
            .Split([' ', '.', '-', '\''], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 3)
            .ToHashSet();

        return Tokens(a).Overlaps(Tokens(b));
    }

    private static string Normalize(string s)
    {
        var d = s.Replace('ı', 'i').Replace('İ', 'I').Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));

        return sb.ToString();
    }

    /// <summary>
    /// Token sayıları (usageMetadata): arama sonuçları modele girdi olarak verildiği için toolUsePromptTokenCount girdiye, düşünme (thoughtsTokenCount) çıktıya eklenir.
    /// İkisi de bu şekilde faturalanır.
    /// </summary>
    /// <param name="root">Gemini cevabının kök JSON elemanı</param>
    /// <returns>Faturalanan token sayıları</returns>
    private static AiCompletion ReadCompletion(JsonElement root)
    {
        var u = root.TryGetProperty("usageMetadata", out var meta) ? meta : default;
        int? Sum(string a, string b)
        {
            var x = AiCompletion.ReadInt(u, a);
            var y = AiCompletion.ReadInt(u, b);

            return x is null && y is null ? null : (x ?? 0) + (y ?? 0);
        }

        return new AiCompletion("", Sum("promptTokenCount", "toolUsePromptTokenCount"), Sum("candidatesTokenCount", "thoughtsTokenCount"));
    }

    /// <summary>
    /// Faturalanan Google araması sayısı: groundingMetadata.webSearchQueries içindeki boş olmayan, benzersiz sorgular (Google boş sorguları saymaz).
    /// Gemini düşünme sırasında arama yaptığında groundingMetadata hiç gelmeyebiliyor; istem aramayı zorunlu tuttuğu için bu durumda en az 1 sorgu yapıldığı varsayılır (maliyet eksik görünmesin).
    /// </summary>
    /// <param name="candidate">Gemini cevabındaki aday (candidates[0])</param>
    /// <returns>Faturalanan Google araması sayısı</returns>
    public static int CountSearchQueries(JsonElement candidate)
    {
        if (!candidate.TryGetProperty("groundingMetadata", out var meta) || meta.ValueKind != JsonValueKind.Object)
            return 1;

        if (!meta.TryGetProperty("webSearchQueries", out var queries) || queries.ValueKind != JsonValueKind.Array)
            return meta.TryGetProperty("groundingChunks", out _) ? 1 : 0;

        return queries.EnumerateArray()
            .Where(q => q.ValueKind == JsonValueKind.String)
            .Select(q => q.GetString()!.Trim())
            .Where(q => q.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
    }

    /// <summary>
    /// Model metninden JSON'u ayıklar (kod bloğu veya önündeki açıklama atlanır); JSON yoksa JsonException fırlatır.
    /// </summary>
    /// <param name="text">Modelin cevap metni</param>
    /// <returns>Ayrıştırılmış model cevabı</returns>
    private static RawResponse ParseResponse(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            throw new JsonException("Absence response contains no JSON object.");

        return JsonSerializer.Deserialize<RawResponse>(text[start..(end + 1)], JsonOpts)
               ?? throw new JsonException("Empty absence response.");
    }

    /// <summary>
    /// Modelin yazdığı kaynaklar (yalnızca groundingChunks yoksa kullanılır, sonra açılabilirliği denetlenir).
    /// </summary>
    /// <param name="parsed">Ayrıştırılmış model cevabı</param>
    /// <returns>Modelin yazdığı kaynaklar</returns>
    private static IReadOnlyList<AbsenceSource> ModelSources(RawResponse parsed) =>
        (parsed.Sources ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x.Url))
            .Select(x => new AbsenceSource(x.Title?.Trim() ?? "", x.Url!.Trim()))
            .DistinctBy(x => x.Url, StringComparer.OrdinalIgnoreCase)
            .Take(MaxSources)
            .ToList();

    /// <summary>
    /// Eksik oyuncu listesi: takım adını fikstürle eşler, durumu normalize eder, kadroyla eşleştirir (mevki, fotoğraf), tekrarları atar.
    /// </summary>
    /// <param name="parsed">Ayrıştırılmış model cevabı</param>
    /// <param name="match">Maç özet bilgisi</param>
    /// <param name="teamSquads">Takım kadroları</param>
    /// <returns>Takım eksik oyuncu listesi</returns>
    private static IReadOnlyList<TeamAbsence> ParsePlayers(RawResponse parsed, MatchSummary match,
        IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> teamSquads)
    {
        return (parsed.Players ?? [])
            .Select(p => (Team: ResolveTeam(p.Team, match), p))
            .Where(x => x.Team is not null && !string.IsNullOrWhiteSpace(x.p.Player))
            .Select(x => SquadMatcher.Enrich(
                new TeamAbsence(x.Team!, x.p.Player!.Trim(), NormalizeStatus(x.p.Status), LocalizedText.Of(x.p.Reason, x.p.ReasonEn)),
                x.p.PlayerId is >= 1 and <= int.MaxValue ? (int)x.p.PlayerId.Value : null,
                teamSquads.TryGetValue(x.Team!, out var squad) ? squad : []))
            .DistinctBy(a => (a.Team, a.Player.ToLowerInvariant()))
            .GroupBy(a => a.Team)
            .SelectMany(g => g.Take(MaxPlayersPerTeam))
            .ToList();
    }

    /// <summary>
    /// Model cevabındaki takım adını fikstürdeki adla eşler: önce birebir, olmazsa biri diğerini içeriyorsa (ör. "Trabzonspor A.Ş." =&gt; "Trabzonspor").
    /// Tanınmayan takım için null.
    /// </summary>
    /// <param name="team">Model cevabındaki takım adı</param>
    /// <param name="match">Maç özet bilgisi</param>
    /// <returns>Fikstürdeki takım adı veya null</returns>
    private static string? ResolveTeam(string? team, MatchSummary match)
    {
        if (string.IsNullOrWhiteSpace(team))
            return null;

        var t = team.Trim();
        foreach (var name in new[] { match.HomeTeam, match.AwayTeam })
            if (string.Equals(t, name, StringComparison.OrdinalIgnoreCase))
                return name;
        foreach (var name in new[] { match.HomeTeam, match.AwayTeam })
            if (t.Contains(name, StringComparison.OrdinalIgnoreCase) || name.Contains(t, StringComparison.OrdinalIgnoreCase))
                return name;

        return null;
    }

    /// <summary>
    /// Tanınmayan durum "Doubtful" sayılır: belirsizlik varsa şüpheli göstermek, kesin "oynamayacak" demekten güvenlidir.
    /// </summary>
    /// <param name="status">Model cevabındaki durum</param>
    /// <returns>Normalize edilmiş durum</returns>
    private static string NormalizeStatus(string? status) => status?.Trim().ToLowerInvariant() switch
    {
        "suspended" => TeamAbsence.Suspended,
        "notinsquad" or "not_in_squad" or "not in squad" => TeamAbsence.NotInSquad,
        "injured" => TeamAbsence.Injured,
        _ => TeamAbsence.Doubtful
    };

    /// <summary>
    /// Google'ın döndürdüğü arama kaynakları (groundingMetadata.groundingChunks[].web { uri, title }).
    /// En fazla MaxSources benzersiz kaynak döndürülür.
    /// </summary>
    /// <param name="candidate">Model cevabı</param>
    /// <returns>Ayrıştırılmış kaynak listesi</returns>
    private static IReadOnlyList<AbsenceSource> ParseSources(JsonElement candidate) =>
        GroundingSources(candidate).DistinctBy(s => s.Title.Length > 0 ? s.Title : s.Url).Take(MaxSources).ToList();

    // Aramanın döndürdüğü bütün sayfalar (Google'ın yönlendirme adresleri).
    private static IReadOnlyList<string> SearchPages(JsonElement candidate) => GroundingSources(candidate).Select(s => s.Url).ToList();

    private static IReadOnlyList<AbsenceSource> GroundingSources(JsonElement candidate)
    {
        if (!candidate.TryGetProperty("groundingMetadata", out var meta)
            || !meta.TryGetProperty("groundingChunks", out var chunks)
            || chunks.ValueKind != JsonValueKind.Array)

            return [];

        return chunks.EnumerateArray()
            .Where(c => c.TryGetProperty("web", out _))
            .Select(c => c.GetProperty("web"))
            .Select(w => new AbsenceSource(
                w.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
                w.TryGetProperty("uri", out var u) ? u.GetString() ?? "" : ""))
            .Where(s => s.Url.Length > 0)
            .ToList();
    }

    /// <summary>
    /// Modelin JSON cevabı; Referee, Form, Lineups, Broadcast, GlobalInterest, AiScores ve Penalties ham (JsonElement) okunur.
    /// Biri bozuk gelse de eksik oyuncu listesi ayrıştırılabilsin.
    /// </summary>
    private sealed record RawResponse(List<RawPlayer>? Players, List<RawSource>? Sources, JsonElement? Referee, JsonElement? Form = null,
        JsonElement? Lineups = null, JsonElement? Broadcast = null, JsonElement? GlobalInterest = null, JsonElement? ClosedDoors = null,
        JsonElement? AiScores = null, JsonElement? Penalties = null);

    /// <summary>
    /// closedDoors: true ya da "true" metni; diğer her değer null (bilinmiyor / seyircili).
    /// </summary>
    /// <param name="raw">Model cevabındaki closedDoors</param>
    /// <returns>Maç seyircisizse true, değilse null</returns>
    public static bool? Closed(JsonElement? raw) =>
        raw is { ValueKind: JsonValueKind.True } || (raw is { ValueKind: JsonValueKind.String } s && bool.TryParse(s.GetString(), out var closed) && closed) ? true : null;

    /// <summary>
    /// globalInterest: sayı ya da sayı metni ("80"); 0-100 aralığına sıkıştırılır, okunamazsa null (sıralamada lig puanı kullanılır).
    /// </summary>
    /// <param name="raw">Model cevabındaki globalInterest</param>
    /// <returns>0-100 arası ilgi puanı veya null</returns>
    public static int? Interest(JsonElement? raw)
    {
        double? value = raw switch
        {
            { ValueKind: JsonValueKind.Number } n => n.GetDouble(),
            { ValueKind: JsonValueKind.String } s when double.TryParse(s.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
            _ => null
        };

        return value is { } v && double.IsFinite(v) ? (int)Math.Round(Math.Clamp(v, 0, 100)) : null;
    }

    /// <summary>
    /// Broadcast alanı model cevabında metin beklenir ama dizi (["beIN SPORTS 1"]) ya da nesne de gelebilir; metin ya da dizinin / nesnenin ilk metni alınır.
    /// Alan JsonElement okunur: tür beklenmedik olsa da cevabın geri kalanı (eksikler, hakem, form) kaybolmaz.
    /// </summary>
    /// <param name="raw">Model cevabındaki broadcast</param>
    /// <returns>Biçimlenmiş kanal adı veya null</returns>
    public static string? Broadcaster(JsonElement? raw) => raw switch
    {
        { ValueKind: JsonValueKind.String } s => Broadcaster(s.GetString()),
        { ValueKind: JsonValueKind.Array } a => Broadcaster(a.EnumerateArray().FirstOrDefault(x => x.ValueKind == JsonValueKind.String) is
            { ValueKind: JsonValueKind.String } first ? first.GetString() : null),
        { ValueKind: JsonValueKind.Object } o => Broadcaster(o.EnumerateObject().Select(p => p.Value)
            .FirstOrDefault(x => x.ValueKind == JsonValueKind.String) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null),
        _ => null
    };

    /// <summary>
    /// Yayıncı adı: 2-60 karakter, harf içeren tek satır ("beIN SPORTS 1"); "null", "bilinmiyor" gibi cevaplar ve uzun açıklamalar atılır (ekranda başlıkta gösterilir, cümle olmamalı).
    /// Kabul edilen ad BroadcasterName ile tek biçime getirilir; numaralı kanal da yazılmışsa numarasız marka ("beIN SPORTS") Precise ile atılır.
    /// </summary>
    /// <param name="raw">Model cevabındaki kanal adı</param>
    /// <returns>Biçimlenmiş kanal adı veya null</returns>
    public static string? Broadcaster(string? raw)
    {
        var s = raw?.Trim();
        if (string.IsNullOrEmpty(s) || s.Length is < 2 or > 60 || s.Contains('\n') || !s.Any(char.IsLetter))
            return null;

        string[] unknown = ["null", "none", "unknown", "bilinmiyor", "belli değil", "yok", "n/a"];

        return unknown.Contains(s, StringComparer.OrdinalIgnoreCase) ? null : Precise(s);
    }

    /// <summary>
    /// Kanal adında büyük harfle kalan kısaltmalar (bunlar dışında tamamı büyük en fazla 3 harflik parçalar da korunur).
    /// </summary>
    private static readonly HashSet<string> BroadcastAcronyms = new(StringComparer.OrdinalIgnoreCase)
    {
        "TRT", "TNT", "HBO", "ATV", "NTV", "TV", "TV8", "TOD", "DAZN", "BBC", "ESPN", "CBC", "HD"
    };

    /// <summary>
    /// Birden fazla kanalı ayıran yazımlar: virgül, "/", ";", " ve ", " and ", " &amp; ", " + ".
    /// Rakamdan önceki virgül ayırıcı değildir: "TV8,5" tek kanaldır.
    /// </summary>
    private static readonly Regex ChannelSeparator = new(@"\s*(?:,(?!\d)|[;/])\s*|\s+(?:ve|and|&|\+)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// Markanın kendi yazımı: "Bein Sports Max 1" =&gt; "beIN SPORTS MAX 1" (kelime kelime biçimlemeden sonra uygulanır).
    /// </summary>
    private static readonly Regex BeinBrand = new(@"^Bein Sports(?: (Max|Haber))?\b", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// Kanal adı tek biçimde: kelime başları büyük ("tabii spor" =&gt; "Tabii Spor"); bilinen kısaltmalar (TRT, TNT…) ve tamamı büyük en fazla 3 harflik parçalar korunur.
    /// Markanın kendi yazımı kullanılır ("beIN SPORTS 1", "beIN SPORTS MAX 1").
    /// Birden fazla kanal virgülle yazılır ("TRT Spor ve beIN SPORTS MAX 1" =&gt; "TRT Spor, beIN SPORTS MAX 1"); aynı kanal bir kez yazılır.
    /// Invariant: Türkçe kuralla "TIVIBU" =&gt; "tıvıbu" olmasın; okunurken de uygulanır (ForecastService.WithLiveDetailsAsync, MatchesController.GetFeatured).
    /// </summary>
    /// <param name="name">Kanal adı</param>
    /// <returns>Biçimlenmiş kanal adı</returns>
    public static string BroadcasterName(string name) =>
        string.Join(", ", Channels(name));

    /// <summary>
    /// Araştırmanın bulduğu kanal: BroadcasterName biçimi; kanal kalmazsa null.
    /// Numarasız marka ("beIN SPORTS") yalnızca aynı markanın numaralı kanalı da yazılmışsa atılır ("beIN SPORTS, beIN SPORTS 2" =&gt; "beIN SPORTS 2"); tek başına ise gösterilir: numara bilinmese de yayıncı bilgisi boş kalmaz.
    /// </summary>
    /// <param name="name">Kanal adı (birden fazla olabilir)</param>
    /// <returns>Kanallar ya da null</returns>
    public static string? Precise(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var channels = Channels(name);
        var numbered = channels.Any(c => c.StartsWith("beIN SPORTS ", StringComparison.Ordinal) && !string.Equals(c, "beIN SPORTS HD", StringComparison.Ordinal));
        if (numbered)
            channels = [.. channels.Where(c => !string.Equals(c, "beIN SPORTS", StringComparison.Ordinal) && !string.Equals(c, "beIN SPORTS HD", StringComparison.Ordinal))];

        return channels.Count > 0 ? string.Join(", ", channels) : null;
    }

    /// <summary>
    /// Kanal adlarını ayırır ve her birini biçimler; boş ve tekrar edenler atılır.
    /// </summary>
    /// <param name="name">Bir ya da birden fazla kanal adı</param>
    /// <returns>Biçimlenmiş kanal adları</returns>
    private static List<string> Channels(string name) =>
        ChannelSeparator.Split(name)
            .Select(channel => string.Join(' ', channel.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(word => string.Join('-', word.Split('-').Select(TitlePart)))))
            .Where(channel => channel.Length > 0)
            .Select(channel => BeinBrand.Replace(channel, m => "beIN SPORTS" + (m.Groups[1].Success ? " " + m.Groups[1].Value.ToUpperInvariant() : "")))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Tek kelime parçası: kısaltmaysa büyük, değilse ilk harf büyük gerisi küçük; harf yoksa (ör. "1") olduğu gibi.
    /// </summary>
    /// <param name="part">Kanal adının tek kelimesi</param>
    /// <returns>Biçimlenmiş kelime</returns>
    private static string TitlePart(string part)
    {
        var letters = part.Where(char.IsLetter).ToList();
        if (letters.Count == 0)
            return part;

        if (BroadcastAcronyms.Contains(part) || (letters.Count <= 3 && letters.All(char.IsUpper)))
            return part.ToUpperInvariant();

        var lower = part.ToLowerInvariant();
        var first = lower.IndexOf(lower.First(char.IsLetter));

        return lower[..first] + char.ToUpperInvariant(lower[first]) + lower[(first + 1)..];
    }

    private sealed record RawForm(string? Team, string? Last5, string? LastMatchDate = null, string? LastMatchCompetition = null);
    private sealed record RawReferee(string? Name, double? Matches, double? YellowPerMatch, double? RedPerMatch,
        double? PenaltiesPerMatch, double? FoulsPerMatch, string? Style, string? StyleEn, string? Var = null, string? Avar = null,
        string? Country = null);
    private sealed record RawSource(string? Title, string? Url);
    private sealed record RawPlayer(string? Team, string? Player, string? Status, string? Reason, string? ReasonEn, double? PlayerId = null);
}
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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
    /// <summary>Maçın eksik oyuncu raporu. Maç günü "Ready", yakın günlerde "Preliminary", daha ileride "Pending"; hata/kapalıysa "Unavailable". Hiçbir zaman exception fırlatmaz.</summary>
    Task<AbsenceReport> GetAsync(MatchSummary match, CancellationToken ct);
}

/*
 * Maç günü, Gemini'nin Google araması (tools: google_search) ile iki takımın eksik oyuncularını çıkarır.
 * - Maç gününe Absences:PreliminaryDaysAhead günden fazla varsa arama yapılmaz ("Pending").
 * - Bu aralıktaysa şu ana kadar açıklananlar taranır ("Preliminary", ön bilgi). Ön bilgi ayrı anahtarla
 *   Absences:PreliminaryCacheHours (en geç maç gününün başına) kadar önbellekte kalır, sonra yeniden taranır; maç günü
 *   ayrıca taranır ("Ready"). Kadro, ceza ve UEFA listesi bilgisi maç gününe doğru netleştiği için ön bilgi kesin sayılmaz.
 * - Kaynakta açıkça yazmayan oyuncu eklenmez; kesinleşmeyen her durum "Doubtful" (şüpheli) olarak yazılır.
 * - Sonuç Absences:CacheMinutes kadar önbellekte kalır; başarısız deneme 15 dk önbelleğe alınır (ücretli aramayı tekrarlamamak için).
 * - Fail-open: kapalı, anahtar yok, ücretsiz katman (400), kota veya geçersiz cevap → "Unavailable"; tahmin akışı durmaz.
 * - Her gerçek arama (önbellekten gelmeyen) AI kullanım raporuna (ai_usages, Purpose=Absences) token ve sorgu sayısıyla yazılır.
 * - Absences:MonthlySearchLimit: bu ayki sorgu sayısı sınıra ulaştıysa arama yapılmaz ("Unavailable"), ay başında açılır.
 * - Kaynaklar: Google'ın döndürdüğü arama kaynakları (groundingChunks); Gemini bazen bunları göndermediği için yoksa
 *   modelin cevabına yazdığı adresler açılabilir olduğu denetlenerek kullanılır (ISourceLinkChecker).
 * - Hakem: aynı aramada (ek maliyet yok) atanan hakem ve kart eğilimi istenir. API-Football hakemi biliyorsa (MatchSummary.Referee)
 *   ad oradan verilir ve ekranda o ad gösterilir; modelin bulduğu hakem farklı kişiyse istatistikleri kullanılmaz.
 *   Hakem bulunamazsa Referee null'dır; makul aralık dışındaki sayılar atılır. Hakem kısmı ayrıştırılamazsa eksik oyuncu
 *   listesi yine kullanılır.
 * - Form: aynı aramada (ek maliyet yok) iki takımın son 5 maçı, lig sırası, bu maçtaki sahaya göre gol ve xG ortalamaları
 *   istenir. Makul aralık dışındaki sayılar atılır; hiç verisi olmayan takım listeye girmez. Ayrıştırılamazsa form boş
 *   kalır, eksik oyuncu ve hakem bilgisi yine kullanılır.
 * - Dinlenme: aynı aramada her takımın bir önceki resmi maçının tarihi ve turnuvası istenir (ek maliyet yok). Gün farkı
 *   modele bırakılmaz, prompt hazırlanırken kodda hesaplanır; maçtan sonraki veya 30 günden eski tarih atılır.
 * - Kadro: arama öncesi iki takımın kadrosu (API-Football /players/squads, takım başına haftada bir istek) prompt'a
 *   "id: ad" listesi olarak eklenir; model eksik oyuncu için playerId döndürür. Id kadroda yoksa isimle eşlenir
 *   (SquadMatcher). Eşleşen oyuncuya mevki, numara ve fotoğraf eklenir. Kadro alınamazsa (takım id'si yok, kota, hata)
 *   liste eskisi gibi yalnızca adla döner (fail-open).
 * - PPDA: aynı aramada form ile birlikte takımın sezon PPDA değeri istenir (3-30 aralığı dışı atılır).
 * - Muhtemel 11: aynı aramada basının muhtemel 11'leri istenir (ek arama yok). Tam 11 farklı oyuncu yoksa o takım atılır;
 *   oyuncular kadroyla (SquadMatcher) eşlenip numara/mevki/fotoğraf eklenir. Resmi 11 ayrıca API-Football'dan gelir.
 */
public sealed class GeminiAbsenceResearcher(
    HttpClient http,
    IRedisCacheService cache,
    IOptions<AiOptions> aiOptions,
    IOptions<AbsencesOptions> absenceOptions,
    IAiUsageStore usageStore,
    ISourceLinkChecker linkChecker,
    IOddsProvider squads,
    ILogger<GeminiAbsenceResearcher> logger) : IAbsenceResearcher
{
    private const int MaxPlayersPerTeam = 20;
    private const int MaxSources = 5;
    // Prompt'a eklenen kadro sınırı (takım başına); token maliyetini sınırlar.
    private const int MaxSquadInPrompt = 40;
    private static readonly TimeSpan FailureCacheTtl = TimeSpan.FromMinutes(15);

    // Model sayıları bazen tırnak içinde yazar ("4.8"); bunlar da okunur.
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    public const string SystemPrompt = """
        Sen bir futbol veri asistanısın. Google araması yaparak verilen maçta iki takımın OYNAYAMAYACAK veya
        oynaması ŞÜPHELİ oyuncularını, maçın HAKEMİNİ, iki takımın güncel FORMUNU ve MUHTEMEL 11'lerini bul.

        Kaynaklar: son 7 gündeki resmi açıklamalar (kulüp, lig/federasyon, UEFA), teknik direktörün maç öncesi
        basın toplantısı ve güvenilir spor haberleri. Eski haberleri kullanma.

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
          Yalnızca Türkiye'deki yayıncı: maçın kendi ülkesindeki kanal (ör. Hollanda'da ESPN, İngiltere'de Sky Sports)
          Türkiye yayıncısı değildir; Türkiye'deki yayıncıyı bulamadıysan null yaz. Tek bir metin yaz (liste değil).

        Form (iki takım için ayrı ayrı; bu sezon, maç gününe kadar oynanmış maçlar):
        - last5: son 5 resmi maçın sonucu, EN YENİ ÖNCE, W (galibiyet), D (beraberlik), L (yenilgi) harfleriyle (ör. "WWDLW").
        - leaguePosition: lig tablosundaki güncel sırası (lig dışı turnuvadaysa kendi ligindeki sırası).
        - venueMatches, venueGoalsFor, venueGoalsAgainst: bu maçtaki sahaya göre; ev sahibi için İÇ SAHA, deplasman takımı
          için DEPLASMAN lig maçları. Maç sayısı ile maç başına attığı ve yediği gol ortalaması.
        - xgFor, xgAgainst: aynı maçların maç başına beklenen gol (xG) ortalaması (FBref, Understat, Sofascore, FotMob vb.).
          Bulamazsan null yaz.
        - ppda: takımın bu sezonki PPDA değeri (rakibin pas sayısı / savunma aksiyonu; düşük = yoğun pres; FBref, Understat,
          Opta, WhoScored vb.). Bulamazsan null yaz; tahmin etme.
        - lastMatchDate: takımın BU MAÇTAN HEMEN ÖNCEKİ resmi maçının tarihi, "yyyy-MM-dd" (lig, kupa, Avrupa kupaları
          dahil; hazırlık maçları hariç). Bu maçtan önce oynanacak, fikstürde planlı bir maçı varsa onun tarihini yaz. lastMatchCompetition: o maçın turnuvası (ör. "UEFA Avrupa Ligi", "Türkiye Kupası").
          Emin değilsen ikisini de null yaz.
        - Bulamadığın her alanı null yaz; sayı veya sonuç uydurma. team alanına iki takım adından birini birebir yaz.
        - Form bilgisinin kaynaklarını da sources listesine ekle.

        Muhtemel 11 (iki takım için ayrı ayrı):
        - Resmi ilk 11 açıklandıysa onu, açıklanmadıysa güvenilir basının (maç önü haberleri, teknik direktör açıklaması,
          Sofascore/FotMob muhtemel kadro) muhtemel 11'ini yaz. Tam 11 oyuncu, kaleciden başlayarak.
        - formation: diziliş (ör. "4-2-3-1"); bilinmiyorsa null. Eksik/cezalı listesindeki oyuncuyu 11'e koyma.
        - Bulamadığın takımı listeye ekleme; oyuncu uydurma. team alanına iki takım adından birini birebir yaz.

        JSON şeması:
        { "players": [ { "team": "...", "player": "...", "playerId": 123, "status": "Suspended|NotInSquad|Injured|Doubtful", "reason": "...", "reasonEn": "..." } ],
          "referee": { "name": "...", "matches": 12, "yellowPerMatch": 4.8, "redPerMatch": 0.2, "penaltiesPerMatch": 0.3,
                       "foulsPerMatch": 27.5, "style": "...", "styleEn": "...", "var": "...", "avar": "...", "country": "Turkey" },
          "form": [ { "team": "...", "last5": "WWDLW", "leaguePosition": 3, "venueMatches": 8, "venueGoalsFor": 2.1,
                      "venueGoalsAgainst": 0.9, "xgFor": 1.9, "xgAgainst": 1.0, "ppda": 9.8, "lastMatchDate": "2026-01-15",
                      "lastMatchCompetition": "..." } ],
          "lineups": [ { "team": "...", "formation": "4-2-3-1", "players": [ "Kaleci", "...", "... (11 ad)" ] } ],
          "broadcast": "beIN SPORTS 1",
          "sources": [ { "title": "...", "url": "https://..." } ] }
        Hakem bulunamazsa: "referee": null. Yayıncı bulunamazsa: "broadcast": null
        """;

    public async Task<AbsenceReport> GetAsync(MatchSummary match, CancellationToken ct)
    {
        var opt = absenceOptions.Value;
        var gemini = aiOptions.Value.Gemini;
        if (!opt.Enabled || string.IsNullOrWhiteSpace(gemini.ApiKey))
            return AbsenceReport.UnavailableReport();

        // Konteyner saati İstanbul (TZ); maç günü yerel takvim gününe göre belirlenir.
        var matchDay = match.Kickoff.ToLocalTime().Date;
        var daysAhead = (matchDay - DateTime.Now.Date).Days;
        if (daysAhead > 0 && daysAhead > opt.PreliminaryDaysAhead)
            return AbsenceReport.PendingReport();

        // Ön bilgi maç günü taramasından ayrı anahtarda tutulur: maç günü ilk istekte liste yeniden taranır.
        var preliminary = daysAhead > 0;
        var key = preliminary ? $"absences:v1:pre:{match.Id}" : MatchDayCacheKey(match.Id);
        var cached = await cache.GetAsync<AbsenceReport>(key);
        if (cached is not null)
            return cached;

        if (await MonthlyLimitReachedAsync(opt, ct))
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
            report = await SearchAsync(match, model, usage, preliminary ? daysAhead : 0, ct);
            if (ShouldLookUpVar(report, daysAhead, opt))
                report = await AddVarAsync(match, report, model, ct);
            if (preliminary && report.State == AbsenceReport.Ready)
                report = report with { State = AbsenceReport.Preliminary };
            ttl = preliminary
                ? PreliminaryTtl(matchDay - DateTime.Now, opt)
                : TimeSpan.FromMinutes(Math.Max(1, opt.CacheMinutes));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Absences for fixture {FixtureId} could not be researched; forecasting without them.", match.Id);
            report = AbsenceReport.UnavailableReport();
            ttl = FailureCacheTtl;
        }

        await RecordUsageAsync(match.Id, model, usage, Stopwatch.GetElapsedTime(started));
        await cache.SetAsync(key, report, ttl);
        return report;
    }

    // Maç günü raporunun önbellek anahtarı; maç öncesi yenileme (PreMatchRefreshJob) yeniden tarama için siler.
    public static string MatchDayCacheKey(int fixtureId) => $"absences:v1:{fixtureId}";

    // Ön bilgi: PreliminaryCacheHours, en geç maç gününün başı (00:00); en az 1 dk.
    public static TimeSpan PreliminaryTtl(TimeSpan untilMatchDay, AbsencesOptions opt)
    {
        var ttl = TimeSpan.FromHours(Math.Max(1, opt.PreliminaryCacheHours));
        if (untilMatchDay < ttl) ttl = untilMatchDay;
        return ttl < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : ttl;
    }

    // Sayaç okunamazsa (DB hatası) arama engellenmez: maliyet koruması, özelliği tamamen durdurmamalı.
    private async Task<bool> MonthlyLimitReachedAsync(AbsencesOptions opt, CancellationToken ct)
    {
        if (opt.MonthlySearchLimit <= 0)
            return false;
        try
        {
            var used = await usageStore.SearchQueriesThisMonthAsync(ct);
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

    // Gemini cevap verdiyse (cevap sonradan ayrıştırılamasa bile token ve arama faturalanır) başarılı sayılır.
    // Fail-open ve CancellationToken.None: kayıt yazılamasa da, istemci bağlantıyı kapatsa da rapor dönülür.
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

    // SearchAsync'in faturalanan kısmı; exception olsa da GetAsync kaydedebilsin diye ayrı tutulur.
    private sealed class SearchUsage
    {
        public AiCompletion? Completion { get; set; }
        public int SearchQueries { get; set; }
        public int? FailedStatusCode { get; set; }
    }

    // daysAhead > 0: maç günü değil (ön bilgi); model bunu bilir, kesinleşmeyen durumları Doubtful yazar.
    private async Task<AbsenceReport> SearchAsync(MatchSummary match, string model, SearchUsage usage, int daysAhead, CancellationToken ct)
    {
        var tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
        var teamSquads = await LoadSquadsAsync(match, ct);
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
            """;

        var (candidate, text) = await GenerateWithSearchAsync(model, SystemPrompt, user, usage, ct);

        var parsed = ParseResponse(text);
        var players = ParsePlayers(parsed, match, teamSquads);
        var sources = ParseSources(candidate);
        if (sources.Count == 0)
            sources = await linkChecker.FilterReachableAsync(ModelSources(parsed), ct);

        return new AbsenceReport(AbsenceReport.Ready, players, sources, DateTimeOffset.Now, ParseRefereeSafe(parsed, match),
            ParseFormSafe(parsed, match), ParseLineupsSafe(parsed, match, teamSquads, players), Broadcaster(parsed.Broadcast));
    }

    // İki takımın kadrosu (takım adı → kadro). Takım id'si yoksa o takım atlanır; hata olursa boş (fail-open).
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>>> LoadSquadsAsync(MatchSummary match, CancellationToken ct)
    {
        var result = new Dictionary<string, IReadOnlyList<SquadPlayer>>();
        foreach (var (team, id) in new[] { (match.HomeTeam, match.HomeTeamId), (match.AwayTeam, match.AwayTeamId) })
        {
            if (id is null || result.ContainsKey(team))
                continue;
            try
            {
                var squad = await squads.GetSquadAsync(id.Value, ct);
                if (squad is { Count: > 0 })
                    result[team] = squad;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Squad of team {TeamId} could not be loaded; absences of fixture {FixtureId} are listed by name only.", id, match.Id);
            }
        }
        return result;
    }

    // Kullanıcı mesajına eklenen kadro bölümü: takım başına "id: ad" satırı. Kadro yoksa boş.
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

    // Google Search açık tek Gemini çağrısı: aday (kopya; belge kapandıktan sonra da okunabilir) ve düşünce olmayan metin.
    // Faturalanan kısım (token, arama sayısı) usage'a yazılır; HTTP hatasında exception.
    private async Task<(JsonElement Candidate, string Text)> GenerateWithSearchAsync(
        string model, string system, string user, SearchUsage usage, CancellationToken ct)
    {
        var body = new
        {
            systemInstruction = new { parts = new[] { new { text = system } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = user } } } },
            tools = new[] { new { google_search = new { } } },
            generationConfig = MatchForecast.Infrastructure.AI.Gemini.GeminiThinking.GenerationConfig(aiOptions.Value.MaxTokens, absenceOptions.Value.ThinkingLevel)
        };

        using var res = await http.PostAsJsonAsync($"models/{model}:generateContent", body, ct);
        var raw = await res.Content.ReadAsStringAsync(ct);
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

    /*
     * VAR/AVAR için ikinci, dar kapsamlı arama. Ana arama tek seferde eksik oyuncu, hakem, form ve dinlenmeyi aradığı için
     * VAR atamasını çoğu zaman bulamıyor (atama tablosu arama özetlerinde öne çıkmıyor). Yalnızca şu durumda yapılır:
     * Absences:VarLookup açık, orta hakem bulunmuş, VAR bulunamamış ve maça en fazla VarLookupDaysAhead gün var
     * (atamalar genelde 2-3 gün önce açıklanır). Maliyeti: bir Gemini çağrısı + birkaç Google araması (AI kullanımına yazılır).
     * Hata olursa rapor VAR'sız döner (fail-open).
     */
    public static bool ShouldLookUpVar(AbsenceReport report, int daysAhead, AbsencesOptions opt) =>
        opt.VarLookup && report.Referee is { Var: null } && daysAhead <= opt.VarLookupDaysAhead;

    private const string VarSystemPrompt = """
        Futbol maçlarının hakem atamalarını araştıran bir asistansın. Google'da ara.
        Yalnızca verilen maç için resmi atama duyurusunda veya haberlerde açıkça VAR ve AVAR (yardımcı VAR) olarak geçen
        hakemlerin adını yaz. Başka bir maçın ataması, geçmiş sezon veya tahmin kabul edilmez; emin değilsen null yaz.
        Cevabın yalnızca şu JSON olsun: { "var": "Ad Soyad" veya null, "avar": "Ad Soyad" veya null }
        """;

    private async Task<AbsenceReport> AddVarAsync(MatchSummary match, AbsenceReport report, string model, CancellationToken ct)
    {
        var referee = report.Referee!;
        var tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
        var user = $"""
            Maç: {match.HomeTeam} - {match.AwayTeam}
            Turnuva: {match.League} ({match.Country})
            Tarih: {match.Kickoff.ToLocalTime().ToString("dd MMMM yyyy HH:mm", tr)}
            Orta hakem: {referee.Name}
            Bu maçın VAR ve AVAR hakemleri kim? Türkiye maçlarında TFF'nin hakem atama duyurusu ve spor haberleri
            ("VAR'da ... görev yapacak") kaynaktır; diğer liglerde federasyonun veya UEFA'nın atama duyurusu.
            """;

        var usage = new SearchUsage();
        var started = Stopwatch.GetTimestamp();
        try
        {
            var (candidate, text) = await GenerateWithSearchAsync(model, VarSystemPrompt, user, usage, ct);
            var (varName, avarName) = ParseVar(text, referee.Name);
            if (varName is null && avarName is null)
                return report;

            // VAR kaynağı (en fazla 2) listede yer bulsun diye ana aramanın kaynaklarından o kadar yer açılır.
            var varSources = ParseSources(candidate).Take(2).ToList();
            var sources = report.Sources.Take(MaxSources - varSources.Count)
                .Concat(varSources)
                .DistinctBy(s => s.Url, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return report with { Referee = referee with { Var = varName, Avar = avarName }, Sources = sources };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "VAR lookup for fixture {FixtureId} failed; report kept without VAR.", match.Id);
            return report;
        }
        finally
        {
            await RecordUsageAsync(match.Id, model, usage, Stopwatch.GetElapsedTime(started));
        }
    }

    // VAR araması cevabı → (VAR, AVAR). Ana aramadaki kurallar geçerli: makul bir ad, orta hakemle aynı kişi değil,
    // AVAR VAR ile aynıysa atılır. JSON yoksa veya bozuksa (null, null).
    public static (string? Var, string? Avar) ParseVar(string text, string referee)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            return (null, null);
        try
        {
            var raw = JsonSerializer.Deserialize<RawVar>(text[start..(end + 1)], JsonOpts);
            var varName = OfficialName(raw?.Var, referee);
            var avarName = OfficialName(raw?.Avar, referee);
            if (avarName is not null && varName is not null && SamePerson(varName, avarName))
                avarName = null;
            return (varName, avarName);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private sealed record RawVar(string? Var, string? Avar);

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

    /*
     * Model cevabındaki muhtemel 11'ler (ev sahibi önce). Oyuncu adı metin ya da { "name": ... } olabilir.
     * Tam 11 farklı ad yoksa takım atılır (eksik/uydurma liste göstermektense hiç göstermemek). Kesin eksik (cezalı,
     * sakat, kadroda yok) olarak listelenen oyuncuyu içeren 11 de atılır: model kendi çıktısıyla çelişiyor demektir.
     * Diziliş "4-2-3-1" biçiminde ve toplamı 10 değilse null.
     */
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

    // "4-2-3-1" (2-5 sayı, her biri 1-6, toplam 10); değilse null.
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

    /*
     * Model cevabındaki form dizisi → TeamForm listesi (ev sahibi önce). Tanınmayan takım ve hiç geçerli verisi olmayan
     * takım atılır. last5 yalnızca W/D/L (Türkçe G/B/M de kabul edilir, çevrilir) ve en fazla 5 harf; aralık dışı sayı null.
     */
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
                return new TeamForm(
                    x.Team!,
                    NormalizeLast5(x.f.Last5),
                    x.f.LeaguePosition is >= 1 and <= 40 ? (int)Math.Round(x.f.LeaguePosition.Value) : null,
                    x.f.VenueMatches is >= 1 and <= 60 ? (int)Math.Round(x.f.VenueMatches.Value) : null,
                    InRange(x.f.VenueGoalsFor, 0, 6),
                    InRange(x.f.VenueGoalsAgainst, 0, 6),
                    InRange(x.f.XgFor, 0, 5),
                    InRange(x.f.XgAgainst, 0, 5),
                    lastMatch,
                    // Turnuva adı yalnızca geçerli tarihle birlikte anlamlı; aşırı uzun metin atılır.
                    lastMatch is not null && competition is { Length: > 0 and <= 60 } ? competition : null,
                    InRange(x.f.Ppda, 3, 30));
            })
            .Where(f => f.HasData)
            .DistinctBy(f => f.Team)
            .ToList();

        return items.OrderBy(f => f.Team == match.HomeTeam ? 0 : 1).ToList();
    }

    // Son maç bu maçtan önce (aynı gün değil) ve en fazla 30 gün önce olmalı; değilse güvenilmez sayılır.
    private static DateOnly? ParseLastMatchDate(string? s, DateOnly matchDay) =>
        DateOnly.TryParseExact(s?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
        && d < matchDay && d >= matchDay.AddDays(-30)
            ? d
            : null;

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
            if (mapped == '?') return null; // bilinmeyen harf → sonuçlara güvenilmez
            if (mapped != '\0') letters.Append(mapped);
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

    /*
     * Model cevabındaki hakem nesnesi → RefereeInfo.
     * - officialName (API-Football) varsa gösterilen ad odur. Modelin bulduğu ad farklı bir kişiyse (ortak soyad/ad parçası yok)
     *   istatistik ve tarz atılır, yalnızca ad kalır (yanlış kişinin sayıları gösterilmesin).
     * - Makul aralık dışındaki sayı null yapılır (ör. maç başı 30 sarı kart).
     * - Ne ad ne istatistik varsa null.
     */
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

    // VAR/AVAR adı: makul uzunlukta, harf içeren ve orta hakemle aynı kişi olmayan bir ad; değilse null.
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

    // "Halil Umut Meler" ~ "H. U. Meler" ~ "Meler": aksan ve büyük/küçük harf yok sayılır, 3+ harfli ortak parça yeterli.
    private static bool SamePerson(string a, string b)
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

    /*
     * Token sayıları (usageMetadata): arama sonuçları modele girdi olarak verildiği için toolUsePromptTokenCount girdiye,
     * düşünme (thoughtsTokenCount) çıktıya eklenir; ikisi de böyle faturalanır.
     */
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

    /*
     * Faturalanan Google araması sayısı: groundingMetadata.webSearchQueries içindeki boş olmayan, benzersiz sorgular
     * (Google boş sorguları saymaz). Gemini düşünme sırasında arama yaptığında groundingMetadata hiç gelmeyebiliyor;
     * istem aramayı zorunlu tuttuğu için bu durumda en az 1 sorgu yapıldığı varsayılır (maliyet eksik görünmesin).
     */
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

    // Model metninden JSON'u ayıklar (kod bloğu veya önündeki açıklama atlanır).
    private static RawResponse ParseResponse(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            throw new JsonException("Absence response contains no JSON object.");

        return JsonSerializer.Deserialize<RawResponse>(text[start..(end + 1)], JsonOpts)
               ?? throw new JsonException("Empty absence response.");
    }

    // Modelin yazdığı kaynaklar (yalnızca groundingChunks yoksa kullanılır, sonra açılabilirliği denetlenir).
    private static IReadOnlyList<AbsenceSource> ModelSources(RawResponse parsed) =>
        (parsed.Sources ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x.Url))
            .Select(x => new AbsenceSource(x.Title?.Trim() ?? "", x.Url!.Trim()))
            .DistinctBy(x => x.Url, StringComparer.OrdinalIgnoreCase)
            .Take(MaxSources)
            .ToList();

    // Takım adını fikstürle eşler, durumu normalize eder, kadroyla eşleştirir (mevki, fotoğraf), tekrarları atar.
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

    // Birebir eşleşme; olmazsa biri diğerini içeriyorsa (ör. "Trabzonspor A.Ş." → "Trabzonspor"). Tanınmayan takım atılır.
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

    // Tanınmayan durum "Doubtful" sayılır: belirsizlik varsa şüpheli göstermek, kesin "oynamayacak" demekten güvenlidir.
    private static string NormalizeStatus(string? status) => status?.Trim().ToLowerInvariant() switch
    {
        "suspended" => TeamAbsence.Suspended,
        "notinsquad" or "not_in_squad" or "not in squad" => TeamAbsence.NotInSquad,
        "injured" => TeamAbsence.Injured,
        _ => TeamAbsence.Doubtful
    };

    // groundingMetadata.groundingChunks[].web { uri, title }; en fazla MaxSources benzersiz kaynak.
    private static IReadOnlyList<AbsenceSource> ParseSources(JsonElement candidate)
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
            .DistinctBy(s => s.Title.Length > 0 ? s.Title : s.Url)
            .Take(MaxSources)
            .ToList();
    }

    // Referee ham bırakılır: bozuk hakem nesnesi eksik oyuncu listesinin ayrıştırılmasını engellemesin.
    private sealed record RawResponse(List<RawPlayer>? Players, List<RawSource>? Sources, JsonElement? Referee, JsonElement? Form = null,
        JsonElement? Lineups = null, JsonElement? Broadcast = null);

    /*
     * broadcast alanı model cevabında metin beklenir ama dizi (["beIN SPORTS 1"]) ya da nesne de gelebilir. Alan
     * JsonElement okunur: tür beklenmedik olsa da cevabın geri kalanı (eksikler, hakem, form) kaybolmaz. Metin ya da
     * dizinin / nesnenin ilk metni alınır.
     */
    public static string? Broadcaster(JsonElement? raw) => raw switch
    {
        { ValueKind: JsonValueKind.String } s => Broadcaster(s.GetString()),
        { ValueKind: JsonValueKind.Array } a => Broadcaster(a.EnumerateArray().FirstOrDefault(x => x.ValueKind == JsonValueKind.String) is
            { ValueKind: JsonValueKind.String } first ? first.GetString() : null),
        { ValueKind: JsonValueKind.Object } o => Broadcaster(o.EnumerateObject().Select(p => p.Value)
            .FirstOrDefault(x => x.ValueKind == JsonValueKind.String) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null),
        _ => null
    };

    // Yayıncı adı: 2-40 karakter, harf içeren tek satır ("beIN SPORTS 1"); "null", "bilinmiyor" gibi cevaplar ve uzun
    // açıklamalar atılır (ekranda başlıkta gösterilir, cümle olmamalı).
    public static string? Broadcaster(string? raw)
    {
        var s = raw?.Trim();
        if (string.IsNullOrEmpty(s) || s.Length is < 2 or > 40 || s.Contains('\n') || !s.Any(char.IsLetter))
            return null;
        string[] unknown = ["null", "none", "unknown", "bilinmiyor", "belli değil", "yok", "n/a"];
        return unknown.Contains(s, StringComparer.OrdinalIgnoreCase) ? null : s;
    }
    private sealed record RawForm(string? Team, string? Last5, double? LeaguePosition, double? VenueMatches,
        double? VenueGoalsFor, double? VenueGoalsAgainst, double? XgFor, double? XgAgainst,
        string? LastMatchDate = null, string? LastMatchCompetition = null, double? Ppda = null);
    private sealed record RawReferee(string? Name, double? Matches, double? YellowPerMatch, double? RedPerMatch,
        double? PenaltiesPerMatch, double? FoulsPerMatch, string? Style, string? StyleEn, string? Var = null, string? Avar = null,
        string? Country = null);
    private sealed record RawSource(string? Title, string? Url);
    private sealed record RawPlayer(string? Team, string? Player, string? Status, string? Reason, string? ReasonEn, double? PlayerId = null);
}
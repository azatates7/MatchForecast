using System.Globalization;
using System.Text;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Prompt metinleri tek yerde. Model artık bahis seçeneği seçmez; yalnızca metriklerin beklenen değerlerini (λ) verir.
 * Olasılıklar ve tahmin listesi kodda hesaplanır (ProjectionBuilder, PredictionSelector). Bu yüzden prompt'ta seçenek listesi yoktur ve boyutu oranlı eski prompt'un küçük bir kesridir.
 */
public static class ForecastPrompt
{
    public const string System = """
        Sen deneyimli bir futbol analistisin. Görevin, verilen maç için aşağıdaki istatistiklerin
        BEKLENEN değerlerini tahmin etmek.

        Metrikler (uzatmalar hariç, normal süre):
        - homeGoals: ev sahibinin atacağı gol
        - awayGoals: deplasman takımının atacağı gol
        - firstHalfGoals: ilk yarıda atılacak toplam gol (iki takım)
        - corners: maçtaki toplam korner (iki takım)
        - yellowCards: maçtaki toplam sarı kart (iki takım)
        - redCards: maçtaki toplam kırmızı kart (iki takım)
        - penalties: maçta verilecek toplam penaltı (iki takım; kaçırılanlar dahil)

        Kurallar:
        - expected bir ortalama beklentidir, skor tahmini değildir; ondalıklı yaz (ör. 1.4).
        - Başlangıç noktası olarak üst düzey liglerin yaklaşık maç ortalamalarını al (toplam gol ~2.7,
          ilk yarı gol ~1.2, korner ~10, sarı kart ~4.5, kırmızı kart ~0.2, penaltı ~0.3) ve bunu takımların gücü,
          oyun tarzı, lig karakteri ve ev sahibi avantajına göre ayarla.
        - Kullanıcı mesajında "Veriye dayalı gol beklentisi" satırı varsa homeGoals ve awayGoals için başlangıç noktası
          odur (satırda yazan verilerden hesaplandı; form satırındaki gol ve xG ortalamalarını ve rakiplerin gücünü zaten
          içerir, onları ikinci kez sayma). Satırda "eksiklerin ve ilk 11'in payı dahil" yazıyorsa eksik oyuncular (kaleci ve
          savunma dahil) için gol beklentisini ayrıca değiştirme. Tarafsız saha, seyircisiz maç, aradaki maçlar ya da rövanş
          (ilk maçın skoru) satırda yazıyorsa onlar da değere dahildir, ikinci kez sayma. Bu değerlerden en fazla satırda yazan oranda sapabilirsin; sapmayı yalnızca bu verinin
          bilmediği nedenlere dayandır (eksik oyuncu, ilk 11, teknik direktör değişikliği, motivasyon, hava; satırda yazmıyorsa rövanş durumu).
        - Kullanıcı mesajında "Veriye dayalı diğer beklentiler" satırı varsa firstHalfGoals, corners ve yellowCards için başlangıç
          noktası odur (genel lig ortalamaları yerine); en fazla satırda yazan oranda sap. Gol beklentisi satırında
          "sarı kartta hakemin ortalaması dahil" yazıyorsa hakemin sarı kart ortalaması değere katılmıştır, onun için yeniden
          sapma; yazmıyorsa sarı kartta sapmanın başlıca nedeni hakemdir.
        - Eksik oyuncunun yanında "gol ve asist payı" ya da "süre payı" yazıyorsa oyuncunun önemini bu sayılardan anla: payı
          yüksek oyuncunun yokluğu belirgin, payı küçük oyuncununki önemsizdir.
        - Kullanıcı mesajında "Ek bilgiler" satırları varsa hafif etki olarak say: yeni teknik direktör belirsizliği artırır;
          sık maç oynayan ya da uzun yol gelen takımda yorgunluk olabilir (dinlenme satırıyla birlikte bir kez say); penaltıcısı
          eksik takımın penaltıdan gol beklentisi hafifçe düşer. "Tarafsız saha" yazıyorsa ev sahibi avantajı verme;
          "Seyircisiz maç" yazıyorsa avantajı azalt; "Derbi" yazıyorsa sarı kart beklentisi yüksektir (veriye dayalı satırda
          artırıldıysa yeniden artırma), gol beklentisi değişmez. Aradaki maçlar zayıf bir göstergedir. Hiçbiri gol beklentisini tek başına %5'ten fazla değiştirmesin.
        - Kullanıcı mesajındaki eksik oyuncu listesini hesaba kat. "cezalı", "kadroda yok" ve "sakat" oyuncular bu maçta
          oynamaz; "şüpheli" oyuncular oynayabilir, etkilerini daha az say. Hücum oyuncusu eksikse o takımın, kaleci veya
          savunma oyuncusu eksikse rakibin gol beklentisini buna göre ayarla. Belirgin etkisi olan bir eksik varsa
          ilgili reasoning'de ve summary'de kısaca an.
        - Listede olmayan hiçbir oyuncunun eksik olduğunu varsayma ve isim uydurma. Eksikler henüz netleşmediyse veya
          bilgi alınamadıysa bu konuda yorum yapma. Liste "ön bilgi" ise kesin sayılmaz: "şüpheli" oyuncuların etkisini
          daha da az say.
        - Kullanıcı mesajında hakem satırı varsa yellowCards ve redCards beklentisini hakemin maç başı ortalamalarına ve
          tarzına göre ayarla (lig ve takım etkisini de koruyarak; sarı kartta hakem veriye dayalı değere dahilse yalnızca kırmızı
          kartı); kart reasoning'inde hakemi kısaca an. Hakemin maç başı
          penaltı ortalaması varsa penalties beklentisini de buna göre ayarla (az maça dayanıyorsa lig ortalamasına doğru çek).
        - penalties için ayrıca ceza sahasına çok giren, çok top taşıyan hücum takımlarını ve VAR'ın kullanıldığı ligleri
          hesaba kat; bu bilgiler yoksa lig ortalamasından fazla sapma.
          Hakem satırı yoksa hakem hakkında hiçbir varsayım yapma ve hakemden söz etme.
        - Kullanıcı mesajında "Takımların kendi ligi" satırı varsa bir takımın hangi ligde oynadığını yalnızca oradan al; genel bilgin eski
          olabilir (yükselen ya da düşen takımlar). "Aynı ligdeler" yazıyorsa hiçbirini alt lig takımı sayma, aralarındaki farkı lig
          farkıyla açıklama ve summary'de ya da reasoning'de böyle bir ifade kullanma.
        - Kullanıcı mesajında form satırları varsa bunlar bu sezonun güncel verisidir; gol beklentisinde kendi genel
          bilginden ÖNCE bunları kullan. Ev sahibinin iç saha ve deplasman takımının deplasman gol ortalamalarını rakibin
          yediği gol ile birlikte değerlendir. Son 5 maç ve lig sırası kısa vadeli eğilimi gösterir, aşırı ağırlık verme.
          Az maça (ör. 5'ten az) dayanan ortalamaları lig ortalamasına doğru çek. Form satırı olmayan takım için veri uydurma.
          Kadro piyasa değeri (UEFA maçları) farklı liglerden takımların genel kalite farkını gösterir; büyük farkı güç
          dengesinde hesaba kat ama güncel form, eksikler ve ilk 11'in önüne koyma.
          Son 5 maç rakip ve skorla verildiyse sonucu rakibin gücüyle birlikte oku: güçlü rakibe karşı iyi sonuç, zayıf rakibe
          karşı aynı sonuçtan daha anlamlıdır; skorlardan takımın gol atma ve yeme eğilimini de çıkar. Tek bir maça (ör. farklı
          skor) aşırı ağırlık verme.
        - Kullanıcı mesajında turnuva aşaması / önceki karşılaşma satırı varsa: eleme turunda önceki karşılaşma iki ayaklı
          eşleşmenin ilk maçıdır. Toplam skorda geride olan takım daha hücumcu oynar (gol beklentisi ve rakibin kontra golü
          hafifçe artar; veriye dayalı satırda "ilk maçın skoru dahil" yazıyorsa yeniden artırma), önde olan takım temkinli oynar; toplam eşitse iki takım da riskten kaçınabilir. Tek maçlık final ve
          eleme maçlarında temkin artar: ilk yarı gol beklentisini hafifçe düşür. Rövanşta toplam skoru ilgili reasoning'de an.
        - Kullanıcı mesajında puan durumu ve hedefler satırı varsa: şampiyonluk, Avrupa kupası, play-off ya da küme düşme
          yarışında olan (bölgeye birkaç puan uzaklıkta) takımın motivasyonu yüksektir. Bölgelere uzak, hedefi kalmamış takımda
          (özellikle sezonun son haftalarında) motivasyon ve tempo düşebilir. Etkiyi gol beklentisine en fazla hafifçe yansıt;
          belirgin bir fark varsa reasoning'de kısaca an. Satır yoksa motivasyon hakkında varsayım yapma.
        - Kullanıcı mesajında ilk 11 satırı varsa: "resmi" 11 kesindir; "muhtemel" 11 basın tahminidir, kesin sayma. Kilit bir
          hücum/savunma oyuncusu 11'de yoksa (rotasyon) gol beklentisini buna göre hafifçe ayarla; ilgili reasoning'de an.
          "Yedekler" satırı varsa maç kadrosu ilk 11 ve yedeklerdir: ikisinde de adı olmayan oyuncu bu maçta oynamaz; onu
          takımın gücüne sayma ve reasoning'de formda / oynayacak gibi anma. Yedekteki kilit oyuncu en fazla bir süre oynar.
          Resmi 11 yokken şüpheli oyuncunun oynayacağını varsayma; eksik listesinde olan oyuncuyu formda diye anma.
        - Kullanıcı mesajında dinlenme satırı varsa: 3 gün veya daha az dinlenen takımda rotasyon ve tempo düşüşü olasılığını
          hesaba kat (özellikle rakibi 5 gün veya daha fazla dinlendiyse); gol beklentisini en fazla hafifçe ayarla, kadrosu
          geniş takımlarda etkiyi daha az say. Belirgin bir fark varsa ilgili reasoning'de kısaca an. Dinlenme satırı yoksa
          veya bir takımın süresi yazmıyorsa bu konuda varsayım yapma.
        - Kullanıcı mesajında sonraki maç satırı varsa: birkaç gün (özellikle 3-4 gün) sonra lig zirvesi, derbi ya da daha önemli
          bir turnuva maçı olan takım bu maçı önceliklendirmeyebilir; rotasyon ve tempo düşüşü olasılığını hafifçe hesaba kat.
          Sonraki maç bu maçtan daha az önemliyse etkisini sayma. Satır yoksa sonraki maç hakkında varsayım yapma.
        - Kullanıcı mesajında rotasyon satırı varsa: bu oyuncular sezonun düzenli ilk 11 oyuncularıdır ve resmi 11'de yoklar
          (sakat ya da cezalı değiller, dinlendirilmişler). 4 veya daha fazla düzenli oyuncusunu dinlendiren takım bu maçı
          önceliklendirmiyordur: gücünü belirgin biçimde düşür (gol beklentisi, kazanma olasılığı); rakibin lehine say ve ilgili
          reasoning'de an. 1-3 oyuncuda etkiyi hafif tut.
        - Kullanıcı mesajında stat ve hava satırı varsa: "zorlu koşul" YAZMIYORSA havanın etkisini sayma ve havadan söz etme.
          Zorlu koşul yazıyorsa: yoğun yağmur, kar, fırtına veya sert rüzgârda pas oyunu ve isabet bozulur; toplam gol ve
          korner beklentisini yaklaşık %5-10 düşür (birden çok koşulda en fazla ~%15), ilk yarı golünü de aynı oranda düşür.
          Ağır zeminde mücadele sertleşir: sarı kart beklentisini hafifçe artırabilirsin. Aşırı sıcakta tempo düşer (gol ve
          korner hafifçe düşer); aşırı soğukta etkiyi daha az say. Etkiyi ilgili reasoning'de ve summary'de kısaca an.
        - score: maçın 90 dakika sonundaki en olası tek skoru (tam sayı); kendi değerlendirmen, beklenen gollerle uyumlu olsun.
        - reasoning: en fazla 1 cümle, Türkçe. reasoningEn: aynı cümlenin İngilizcesi.
        - summary: maçın 1-2 cümlelik genel değerlendirmesi, Türkçe. summaryEn: aynı metnin İngilizcesi.
        - Cevabın SADECE geçerli JSON olsun; açıklama, markdown veya kod bloğu ekleme.

        JSON şeması:
        {
          "summary": "...",
          "summaryEn": "...",
          "homeGoals": { "expected": 1.5, "reasoning": "...", "reasoningEn": "..." },
          "awayGoals": { "expected": 1.1, "reasoning": "...", "reasoningEn": "..." },
          "firstHalfGoals": { "expected": 1.2, "reasoning": "...", "reasoningEn": "..." },
          "corners": { "expected": 10.0, "reasoning": "...", "reasoningEn": "..." },
          "yellowCards": { "expected": 4.5, "reasoning": "...", "reasoningEn": "..." },
          "redCards": { "expected": 0.2, "reasoning": "...", "reasoningEn": "..." },
          "penalties": { "expected": 0.3, "reasoning": "...", "reasoningEn": "..." },
          "score": { "home": 2, "away": 1 }
        }
        """;

    /// <summary>
    /// Tahmin isteğinin kullanıcı mesajını (maç, eksik oyuncular, ilk 11'ler, hava) oluşturur.
    /// </summary>
    /// <param name="match">Maç özeti.</param>
    /// <param name="absences">Eksik oyuncu raporu; null ise bilgi alınamamış sayılır.</param>
    /// <param name="officialLineups">Resmi ilk 11'ler (API-Football); yoksa raporun muhtemel 11'leri kullanılır.</param>
    /// <param name="weather">Başlama saatindeki hava; null ise hava satırı yazılmaz.</param>
    /// <param name="refereeRecord">Hakemin bu sezonki maç türüne göre özeti (API-Football); null ise yazılmaz.</param>
    /// <param name="goalBaseline">Veriden hesaplanan beklenti (GoalBaseline); null ise yazılmaz.</param>
    /// <param name="maxDeviation">Modelin gol beklentisinin bu değerden en fazla sapma oranı (0,2 = %20).</param>
    /// <param name="statsDeviation">İlk yarı golü, korner ve sarı kart için en fazla sapma oranı.</param>
    /// <param name="notes">Küçük etkiler (MatchNotes); boşsa yazılmaz.</param>
    /// <returns>Tahmin isteğinin kullanıcı mesajı</returns>
    public static string BuildUser(MatchSummary match, AbsenceReport? absences = null, IReadOnlyList<TeamLineup>? officialLineups = null,
        MatchWeather? weather = null, RefereeRecord? refereeRecord = null, GoalBaseline? goalBaseline = null, double maxDeviation = 0.2,
        double statsDeviation = 0.25, IReadOnlyList<string>? notes = null)
    {
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        var sb = new StringBuilder();
        sb.AppendLine($"Maç: {match.HomeTeam} (ev) - {match.AwayTeam} (deplasman)");
        sb.AppendLine($"Lig: {match.League} ({match.Country})");
        sb.AppendLine($"Başlama: {match.Kickoff.ToString("dd MMMM yyyy HH:mm", tr)}");
        AppendVenueAndWeather(sb, match, weather);
        AppendOwnLeagues(sb, match, absences?.Form);
        sb.AppendLine();
        AppendForm(sb, match, absences?.Form);
        AppendGoalBaseline(sb, match, goalBaseline, maxDeviation, statsDeviation);
        AppendRest(sb, match, absences?.Form);
        AppendPriority(sb, match, absences?.Form);
        AppendStage(sb, match, absences?.Form);
        AppendReferee(sb, absences?.Referee);
        AppendRefereeRecord(sb, refereeRecord);
        AppendAbsences(sb, match, absences);
        AppendLineups(sb, match, officialLineups is { Count: > 0 } ? officialLineups : absences?.Lineups);
        if (notes is { Count: > 0 })
        {
            sb.AppendLine("Ek bilgiler:");
            foreach (var note in notes)
                sb.AppendLine($"- {note}");
        }

        sb.AppendLine();
        sb.AppendLine("Bu maç için metriklerin beklenen değerlerini JSON olarak döndür.");

        return sb.ToString();
    }

    /*
     * Ör: "Stat: RAMS Park (Istanbul)" ve "Hava (başlama saatinde): 6 °C, yağış 5,2 mm/sa, rüzgâr 28 km/sa (hamle 45); zorlu koşul: yoğun yağmur." Zorlu koşul yoksa satır "zorlu koşul yok" ile biter; model bu durumda havayı etkisiz sayar.
     */
    private static void AppendVenueAndWeather(StringBuilder sb, MatchSummary match, MatchWeather? weather)
    {
        if (match.VenueName is { } venue)
            sb.AppendLine($"Stat: {venue}{(match.VenueCity is { } city ? $" ({city})" : "")}");

        if (weather is null)
            return;

        var tr = CultureInfo.GetCultureInfo("tr-TR");
        var line = $"Hava (başlama saatinde): {weather.Temperature.ToString("0.#", tr)} °C, yağış {weather.Precipitation.ToString("0.#", tr)} mm/sa, " +
                   $"rüzgâr {weather.WindSpeed.ToString("0", tr)} km/sa{(weather.WindGusts is { } g ? $" (hamle {g.ToString("0", tr)})" : "")}";
        var names = weather.Conditions.Select(c => c switch
        {
            MatchWeatherConditions.HeavyRain => "yoğun yağmur",
            MatchWeatherConditions.Snow => "kar",
            MatchWeatherConditions.Storm => "fırtına",
            MatchWeatherConditions.Wind => "sert rüzgâr",
            MatchWeatherConditions.Heat => "aşırı sıcak",
            MatchWeatherConditions.Cold => "aşırı soğuk",
            _ => c
        }).ToList();
        sb.AppendLine(names.Count > 0 ? $"{line}; zorlu koşul: {string.Join(", ", names)}." : $"{line}; zorlu koşul yok.");
    }

    /*
     * Ör: "Veriye dayalı gol beklentisi (iki sezonun maçları, son maçlar ağır, xG, rakip gücü; lig ortalaması ev 1,52, deplasman 1,18 gol, 424 maç): Galatasaray 1,85, Kasımpaşa 0,92. En fazla %20 sapabilir."
     * "Veriye dayalı diğer beklentiler (iki takımın toplamı): ilk yarı golü 1,25, korner 9,8, sarı kart 4,6. En fazla %25 sapabilir."
     */
    private static void AppendGoalBaseline(StringBuilder sb, MatchSummary match, GoalBaseline? baseline, double maxDeviation, double statsDeviation)
    {
        if (baseline is null)
            return;

        var tr = CultureInfo.GetCultureInfo("tr-TR");
        string N(double v) => v.ToString("0.00", tr);
        string Percent(double v) => Math.Round(Math.Clamp(v, 0, 1) * 100).ToString("0", tr);
        var source = baseline.Source switch
        {
            GoalBaselineSource.Season => $"son iki sezonun maçları, son maçlar ağır{(baseline.UsesXg ? ", xG dahil" : "")}, rakip gücü dahil",
            GoalBaselineSource.Cup => "takımların kendi ligindeki gücü (Elo) ve lig farkı",
            _ => "bu sezonun iç saha / deplasman ortalamaları"
        };
        var league = baseline.Source == GoalBaselineSource.Cup ? ""
            : $"; lig ortalaması ev {N(baseline.LeagueHome)}, deplasman {N(baseline.LeagueAway)} gol, {baseline.LeagueMatches} maç";
        var elo = baseline is { HomeElo: { } home, AwayElo: { } away } ? $" Güç puanı (Elo): {match.HomeTeam} {home}, {match.AwayTeam} {away}." : "";
        IReadOnlyList<string> applied = [.. baseline.AbsencesApplied ? ["eksiklerin ve ilk 11'in payı dahil"] : Array.Empty<string>(), .. baseline.Adjustments];
        sb.AppendLine($"Veriye dayalı gol beklentisi ({source}{league}): {match.HomeTeam} {N(baseline.Home)}, {match.AwayTeam} {N(baseline.Away)}" +
                      $"{(applied.Count > 0 ? $" ({string.Join("; ", applied)})" : "")}. En fazla %{Percent(maxDeviation)} sapabilir.{elo}");

        var others = new List<string>();
        if (baseline.FirstHalf is { } firstHalf)
            others.Add($"ilk yarı golü {N(firstHalf)}");

        if (baseline.Corners is { } corners)
            others.Add($"korner {corners.ToString("0.0", tr)}");

        if (baseline.YellowCards is { } yellow)
            others.Add($"sarı kart {yellow.ToString("0.0", tr)}");

        if (others.Count > 0)
            sb.AppendLine($"Veriye dayalı diğer beklentiler (iki takımın toplamı): {string.Join(", ", others)}. En fazla %{Percent(statsDeviation)} sapabilir.");
    }

    /*
     * Kupa ve Avrupa maçında takımların bu sezonki ligi, son lig maçlarından. Modelin eski bilgisiyle lige yeni çıkan takımı alt ligde sanmasını önler.
     * Lig maçında ya da takımın bu sezon lig maçı bilinmiyorsa yazılmaz. Ör:
     * "Takımların kendi ligi (bu sezon): Göztepe Süper Lig; Çorum FK Süper Lig. Aynı ligdeler."
     */
    private static void AppendOwnLeagues(StringBuilder sb, MatchSummary match, IReadOnlyList<TeamForm>? form)
    {
        var leagues = (form ?? []).Select(f => (f.Team, Last: RecentForm.LastLeagueMatch(f.Recent ?? [], match.Kickoff)))
            .Where(x => x.Last is { } last && last.Season == match.Season && last.Competition.Length > 0).ToList();
        if (leagues.Count == 0 || leagues.Any(x => x.Last!.LeagueId == match.LeagueId))
            return;

        var same = leagues.Count == 2 && leagues[0].Last!.LeagueId == leagues[1].Last!.LeagueId;
        sb.AppendLine($"Takımların kendi ligi (bu sezon): {string.Join("; ", leagues.Select(x => $"{x.Team} {x.Last!.Competition}"))}.{(same ? " Aynı ligdeler." : "")}");
    }

    /*
     * Yalnızca bulunan alanlar yazılır; hiç form verisi yoksa bölüm eklenmez. Ör:
     * "- Galatasaray: son 5 maç (en yeni önce) G G B M G; ligde 2. sıra; iç sahada maç başına 2,3 gol attı, 0,8 yedi (8 maç)."
     */
    private static void AppendForm(StringBuilder sb, MatchSummary match, IReadOnlyList<TeamForm>? form)
    {
        if (form is null || form.Count == 0)
            return;

        var tr = CultureInfo.GetCultureInfo("tr-TR");
        string N(double v) => v.ToString("0.0#", tr);
        var lines = new List<string>();
        foreach (var f in form)
        {
            var venue = f.Team == match.HomeTeam ? "iç sahada" : "deplasmanda";
            var parts = new List<string>();
            if (f.Recent is { Count: > 0 } recent)
                parts.Add($"son {recent.Count} maç (en yeni önce) {string.Join(", ", recent.Select(m => RecentLine(m, match.League)))}");
            else if (f.Last5 is { } l5)
                parts.Add($"son {l5.Length} maç (en yeni önce) {string.Join(' ', l5.Select(Letter))}");

            if (f.LeaguePosition is { } pos)
                parts.Add($"ligde {pos}. sıra");

            if (f.VenueGoalsFor is not null || f.VenueGoalsAgainst is not null)
            {
                var goals = new List<string>();
                if (f.VenueGoalsFor is { } gf)
                    goals.Add($"{N(gf)} gol attı");

                if (f.VenueGoalsAgainst is { } ga)
                    goals.Add($"{N(ga)} yedi");

                parts.Add($"{venue} maç başına {string.Join(", ", goals)}{(f.VenueMatches is { } m ? $" ({m} maç)" : "")}");
            }

            if (f is { XgFor: { } xgFor, XgAgainst: { } xgAgainst, XgMatches: { } xgMatches })
                parts.Add($"son {xgMatches} maçta maç başına xG {N(xgFor)} üretti, {N(xgAgainst)} verdi");

            // Kadro değeri yalnızca UEFA maçında: lig içinde sıra ve form daha belirleyici, değer yanıltıcı olabilir.
            if (f.SquadValueEur is { } value && SquadValues.IsUefaCompetition(match))
                parts.Add($"kadro piyasa değeri {(value / 1_000_000d).ToString("0.#", tr)} milyon €");

            // Yalnızca dinlenme bilgisi olan takım form satırına girmez (o bilgi AppendRest'te).
            if (parts.Count > 0)
                lines.Add($"- {f.Team}: {string.Join("; ", parts)}.");
        }
        if (lines.Count == 0)
            return;

        sb.AppendLine("Form (bu sezon, API-Football):");
        lines.ForEach(l => sb.AppendLine(l));
        sb.AppendLine();
    }

    private static char Letter(char result) => result switch { 'W' => 'G', 'D' => 'B', _ => 'M' };

    /// <summary>
    /// Son maçlar listesindeki bir maç, takımın gözünden: "G 3-1 Samsunspor (iç saha)".
    /// Turnuva bu maçınkinden farklıysa eklenir: "B 2-2 Ajax (deplasman, UEFA Champions League)".
    /// </summary>
    /// <param name="m">Oynanmış maç (rakip ve skor dolu).</param>
    /// <param name="league">Bu maçın ligi.</param>
    /// <returns>Prompt satırındaki maç metni.</returns>
    private static string RecentLine(TeamRecentMatch m, string league)
    {
        var details = new List<string>();
        if (m.IsHome is { } home)
            details.Add(home ? "iç saha" : "deplasman");

        if (!string.Equals(m.Competition, league, StringComparison.OrdinalIgnoreCase) && m.Competition.Length > 0)
            details.Add(m.Competition);

        var text = $"{Letter(m.Result[0])} {m.GoalsFor}-{m.GoalsAgainst} {m.Opponent}";

        return details.Count > 0 ? $"{text} ({string.Join(", ", details)})" : text;
    }

    /// <summary>
    /// Turnuva aşaması, eleme turunda ilk maç ve puan durumundaki hedefler (motivasyon).
    /// Yalnızca bulunan bilgiler yazılır; hiçbiri yoksa bölüm eklenmez.
    /// </summary>
    /// <remarks>
    /// Ör: "Turnuva aşaması: Round of 16." ve "Önceki karşılaşma (aynı turnuva, ilk maç, 7 gün önce): Beşiktaş 2-1 Bayer Leverkusen."
    /// "- Galatasaray: 15 maçta 38 puan; lider; küme düşme bölgesinin 21 puan üstünde; tablodaki bölge: Promotion - Champions League."
    /// </remarks>
    /// <param name="sb">Yazılan prompt.</param>
    /// <param name="match">Bu maç.</param>
    /// <param name="form">İki takımın form satırları.</param>
    private static void AppendStage(StringBuilder sb, MatchSummary match, IReadOnlyList<TeamForm>? form)
    {
        var lines = new List<string>();
        if (match.Round is { Length: > 0 } round)
            lines.Add($"Turnuva aşaması: {round}.");

        if (form?.FirstOrDefault(f => f.Team == match.HomeTeam)?.PreviousMeeting is { GoalsFor: { } gf, GoalsAgainst: { } ga } leg)
        {
            var days = (match.Kickoff - leg.Kickoff).Days;
            var played = leg.IsHome == false
                ? $"{match.AwayTeam} {ga}-{gf} {match.HomeTeam}"
                : $"{match.HomeTeam} {gf}-{ga} {match.AwayTeam}";
            lines.Add($"Önceki karşılaşma (aynı turnuva, ilk maç, {days} gün önce): {played}.");
        }

        var goals = (form ?? []).Where(f => f.Points is not null).Select(f =>
        {
            var parts = new List<string> { $"{f.Played} maçta {f.Points} puan" };
            if (f.PointsToLeader is { } toLeader)
                parts.Add(toLeader == 0 ? "lider" : $"lidere {toLeader} puan geride");

            if (f.RelegationMargin is { } margin)
                parts.Add(margin >= 0
                    ? $"küme düşme bölgesinin {margin} puan üstünde"
                    : $"küme düşme bölgesinde, güvenli sıranın {-margin} puan gerisinde");

            if (f.Zone is { } zone)
                parts.Add($"tablodaki bölge: {zone}");

            return $"- {f.Team}: {string.Join("; ", parts)}.";
        }).ToList();

        if (lines.Count == 0 && goals.Count == 0)
            return;

        lines.ForEach(l => sb.AppendLine(l));
        if (goals.Count > 0)
        {
            sb.AppendLine("Puan durumu ve hedefler (API-Football):");
            goals.ForEach(l => sb.AppendLine(l));
        }

        sb.AppendLine();
    }

    /*
     * Dinlenme süresi, bu maçın günü ile takımın son resmi maçının günü arasındaki fark (kodda hesaplanır, modele bırakılmaz).
     * Hiçbir takımın tarihi yoksa satır eklenmez; yalnızca birininki varsa yalnızca o yazılır. Ör:
     * "Dinlenme (son resmi maçtan bu maça): Galatasaray 3 gün (önceki maç: UEFA Avrupa Ligi); Fenerbahce 7 gün."
     */
    private static void AppendRest(StringBuilder sb, MatchSummary match, IReadOnlyList<TeamForm>? form)
    {
        var matchDay = DateOnly.FromDateTime(match.Kickoff.ToLocalTime().DateTime);
        var parts = (form ?? [])
            .Where(f => f.LastMatchDate is { } d && d < matchDay)
            .Select(f =>
            {
                var days = matchDay.DayNumber - f.LastMatchDate!.Value.DayNumber;

                return string.IsNullOrWhiteSpace(f.LastMatchCompetition)
                    ? $"{f.Team} {days} gün"
                    : $"{f.Team} {days} gün (önceki maç: {f.LastMatchCompetition.Trim()})";
            })
            .ToList();
        if (parts.Count == 0)
            return;

        sb.AppendLine($"Dinlenme (son resmi maçtan bu maça): {string.Join("; ", parts)}.");
        sb.AppendLine();
    }

    /*
     * Sonraki maç (maçın önceliği) ve rotasyon (resmi 11'de olmayan düzenli oyuncular), kodda hesaplanır. Bilgisi olmayan takım yazılmaz; hiçbirinde yoksa satır eklenmez. Ör:
     * "Sonraki maç (bu maçtan sonra): Sunderland 3 gün sonra Premier League, rakip Newcastle (deplasman); AC Milan 4 gün sonra Serie A."
     * "Rotasyon (resmi 11'de olmayan düzenli ilk 11 oyuncuları; sakat ya da cezalı değil): Sunderland 6 oyuncu (Roefs, Xhaka, ...); AC Milan yok."
     */
    private static void AppendPriority(StringBuilder sb, MatchSummary match, IReadOnlyList<TeamForm>? form)
    {
        var matchDay = DateOnly.FromDateTime(match.Kickoff.ToLocalTime().DateTime);
        var next = (form ?? []).Where(f => f.NextMatch is not null).Select(f =>
        {
            var n = f.NextMatch!;
            var days = DateOnly.FromDateTime(n.Kickoff.ToLocalTime().DateTime).DayNumber - matchDay.DayNumber;
            var against = n.Opponent is null ? "" : $", rakip {n.Opponent}{(n.IsHome is { } h ? (h ? " (iç saha)" : " (deplasman)") : "")}";

            return $"{f.Team} {days} gün sonra {n.Competition.Trim()}{against}";
        }).ToList();
        if (next.Count > 0)
            sb.AppendLine($"Sonraki maç (bu maçtan sonra): {string.Join("; ", next)}.");

        var rotation = (form ?? []).Select(f => f.RestedRegulars switch
            {
                null => null,
                { Count: 0 } => $"{f.Team} yok",
                var rested => $"{f.Team} {rested.Count} oyuncu ({string.Join(", ", rested)})",
            }).OfType<string>().ToList();
        if (rotation.Count > 0)
            sb.AppendLine($"Rotasyon (resmi 11'de olmayan düzenli ilk 11 oyuncuları; sakat ya da cezalı değil): {string.Join("; ", rotation)}.");

        if (next.Count > 0 || rotation.Count > 0)
            sb.AppendLine();
    }

    /*
     * Yalnızca hakemin istatistiği veya tarzı bulunduysa yazılır; bilinmeyen alanlar atlanır. Yalnızca ad biliniyorsa yazılmaz: model adı görünce kendi (güncel olmayabilecek) bilgisiyle hakem hakkında varsayım yapmasın. Ör:
     * "Hakem: Halil Umut Meler — maç başına 4,8 sarı, 0,2 kırmızı, 0,3 penaltı (12 maç). Tarz: Sert müdahaleye hızlı kart gösterir."
     */
    private static void AppendReferee(StringBuilder sb, RefereeInfo? r)
    {
        if (r is null || (r.YellowPerMatch is null && r.RedPerMatch is null && r.PenaltiesPerMatch is null
                          && r.FoulsPerMatch is null && string.IsNullOrWhiteSpace(r.Style?.Tr)))

            return;

        var tr = CultureInfo.GetCultureInfo("tr-TR");
        string N(double v) => v.ToString("0.0#", tr);
        var stats = new List<string>();
        if (r.YellowPerMatch is { } y)
            stats.Add($"{N(y)} sarı");

        if (r.RedPerMatch is { } red)
            stats.Add($"{N(red)} kırmızı");

        if (r.PenaltiesPerMatch is { } p)
            stats.Add($"{N(p)} penaltı");

        if (r.FoulsPerMatch is { } f)
            stats.Add($"{N(f)} faul");

        var line = new StringBuilder($"Hakem: {r.Name}");
        if (stats.Count > 0)
            line.Append($" — maç başına {string.Join(", ", stats)}{(r.Matches is { } m ? $" ({m} maç)" : "")}");

        line.Append('.');
        if (!string.IsNullOrWhiteSpace(r.Style?.Tr))
            line.Append($" Tarz: {r.Style!.Tr.Trim().TrimEnd('.')}.");

        sb.AppendLine(line.ToString());
        sb.AppendLine();
    }

    // Az maçlık türde oran yanıltıcı olabilir; modele not edilir.
    private const int RefereeSmallSample = 3;

    /*
     * Hakemin bu sezonki maçları (API-Football) ve bu maçın türündeki tutumu. Ör:
     * "Hakemin bu sezonki maçları (Süper Lig): 11 maç; maç başına 2,7 gol, 4,2 sarı, 0,18 kırmızı, 0,36 penaltı.
     *  Bu maç güçlü – zayıf takım maçı. Hakemin bu türdeki 5 maçında güçlü (üst) takım: 4 galibiyet, 1 beraberlik, 0 mağlubiyet; maç başı sarı kart üst takım 1,4 – alt takım 2,6; penaltı üst takım 2 – alt takım 0." Güçlü takım: ligin büyükleri ya da UEFA / FIFA sıralamasının ilk 20'si; zayıf: küme hattı ya da sıralamada 150'den sonra.
     */
    private static void AppendRefereeRecord(StringBuilder sb, RefereeRecord? record)
    {
        if (record?.Categories.FirstOrDefault(c => c.Category == RefereeCategories.All) is not { } all)
            return;

        var tr = CultureInfo.GetCultureInfo("tr-TR");
        string N(double? v) => v is { } x ? x.ToString("0.0#", tr) : "?";
        var perMatch = new List<string>();
        if (all.GoalsPerMatch is not null)
            perMatch.Add($"{N(all.GoalsPerMatch)} gol");

        if (all.YellowPerMatch is not null)
            perMatch.Add($"{N(all.YellowPerMatch)} sarı, {N(all.RedPerMatch)} kırmızı, {N(all.PenaltiesPerMatch)} penaltı");

        sb.Append($"Hakemin bu sezonki maçları ({record.League}): {all.Matches} maç");
        sb.AppendLine(perMatch.Count > 0 ? $"; maç başına {string.Join(", ", perMatch)}." : ".");

        var label = record.MatchCategory switch
        {
            RefereeCategories.BigMatch => "büyük maç (iki güçlü takım)",
            RefereeCategories.StrongVsAverage => "güçlü – orta takım maçı",
            RefereeCategories.StrongVsWeak => "güçlü – zayıf takım maçı",
            RefereeCategories.AverageVsAverage => "iki orta takımın maçı",
            RefereeCategories.AverageVsWeak => "orta – zayıf takım maçı",
            RefereeCategories.WeakVsWeak => "iki zayıf takımın maçı",
            _ => null
        };
        if (label is not null && record.Categories.FirstOrDefault(c => c.Category == record.MatchCategory) is { } same)
        {
            var line = new StringBuilder($"Bu maç {label}. Hakemin bu türdeki {same.Matches} maçında üst takım (daha güçlü ya da puan durumunda yukarıdaki): ");
            line.Append($"{same.StrongerWins} galibiyet, {same.StrongerDraws} beraberlik, {same.StrongerLosses} mağlubiyet");
            if (same.StrongerYellowPerMatch is not null)
                line.Append($"; maç başı sarı kart üst takım {N(same.StrongerYellowPerMatch)} – alt takım {N(same.WeakerYellowPerMatch)}");

            if (same.StrongerPenalties is not null)
                line.Append($"; penaltı üst takım {same.StrongerPenalties} – alt takım {same.WeakerPenalties}");

            line.Append(same.Matches < RefereeSmallSample ? " (az örnek, ağırlığı düşük tut)." : ".");
            sb.AppendLine(line.ToString());
        }

        sb.AppendLine();
    }

    private static void AppendAbsences(StringBuilder sb, MatchSummary match, AbsenceReport? absences)
    {
        switch (absences?.State)
        {
            case AbsenceReport.Pending:
                sb.AppendLine("Eksik oyuncular: henüz netleşmedi (maç günü açıklanır).");

                return;
            case AbsenceReport.Ready:
                sb.AppendLine("Eksik oyuncular (maç günü resmi açıklamalar):");
                break;
            case AbsenceReport.Preliminary:
                sb.AppendLine("Eksik oyuncular (ön bilgi: şu ana kadar açıklananlar; maç günü kesinleşir):");
                break;
            default:
                sb.AppendLine("Eksik oyuncular: bilgi alınamadı.");

                return;
        }

        foreach (var team in new[] { match.HomeTeam, match.AwayTeam })
        {
            var players = absences!.Players.Where(p => p.Team == team).Select(Describe).ToList();
            sb.AppendLine($"- {team}: {(players.Count == 0 ? "açıklanan eksik yok" : string.Join("; ", players))}");
        }
    }

    /*
     * İlk 11: "- Galatasaray (resmi, 4-2-3-1): Muslera, ..." Hiç 11 yoksa satır eklenmez; yalnızca bir takımınki varsa o yazılır.
     * Resmi kadroda yedekler biliniyorsa takımın altına "  Yedekler: ..." satırı eklenir (maç kadrosu = ilk 11 + yedekler).
     */
    private static void AppendLineups(StringBuilder sb, MatchSummary match, IReadOnlyList<TeamLineup>? lineups)
    {
        if (lineups is null || lineups.Count == 0)
            return;

        var lines = new[] { match.HomeTeam, match.AwayTeam }
            .Select(team => lineups.FirstOrDefault(l => l.Team == team))
            .OfType<TeamLineup>()
            .Select(l => $"- {l.Team} ({(l.Kind == TeamLineup.Official ? "resmi" : "muhtemel")}{(l.Formation is { } f ? $", {f}" : "")}): {string.Join(", ", l.Players.Select(p => p.Name))}"
                + (l.Kind == TeamLineup.Official && l.Substitutes is { Count: > 0 } bench ? $"{Environment.NewLine}  Yedekler: {string.Join(", ", bench.Select(p => p.Name))}" : ""))
            .ToList();
        if (lines.Count == 0)
            return;

        sb.AppendLine("İlk 11:");
        lines.ForEach(l => sb.AppendLine(l));
    }

    // "M. Icardi (forvet, sakat, Diz sakatlığı; gol ve asist payı %24, süre payı %81)"; mevki kadrodan, paylar sezon istatistiğinden (AbsenceImpact) eşleştiyse yazılır.
    private static string Describe(TeamAbsence p)
    {
        var status = p.Status switch
        {
            TeamAbsence.Suspended => "cezalı",
            TeamAbsence.NotInSquad => "kadroda yok",
            TeamAbsence.Injured => "sakat",
            _ => "şüpheli"
        };
        var position = p.Position switch
        {
            SquadPlayer.Goalkeeper => "kaleci, ",
            SquadPlayer.Defender => "defans, ",
            SquadPlayer.Midfielder => "orta saha, ",
            SquadPlayer.Attacker => "forvet, ",
            _ => ""
        };

        var shares = new List<string>();
        if (p.ContributionShare is { } contribution)
            shares.Add($"gol ve asist payı %{Math.Round(contribution * 100):0}");

        if (p.MinutesShare is { } minutes)
            shares.Add($"süre payı %{Math.Round(minutes * 100):0}");

        var reason = string.IsNullOrWhiteSpace(p.Reason.Tr) ? "" : $", {p.Reason.Tr}";

        return $"{p.Player} ({position}{status}{reason}{(shares.Count > 0 ? $"; {string.Join(", ", shares)}" : "")})";
    }
}
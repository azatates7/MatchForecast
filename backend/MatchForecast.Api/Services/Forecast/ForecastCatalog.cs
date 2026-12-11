using System.Globalization;
using MatchForecast.Models.Common;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Tahmin listesine girebilecek bir seçenek.
 * - Id: "{marketId}.{sıra}" (eski optionId biçimiyle aynı).
 * - Group: Aynı gruptan en fazla bir seçenek seçilir (ör. 1.5 Üst ve 2.5 Üst birlikte seçilmez).
 * - ReasonFrom: Tahminin gerekçesi bu metriklerin model gerekçelerinden oluşur.
 * - Probability: Projeksiyondan olasılığı hesaplar; gerekli metrik yoksa null döner ve seçenek aday olmaz.
 */
public sealed record CatalogOption(
    string Id,
    int MarketId,
    string Market,
    string Selection,
    LocalizedText Label,
    string Group,
    StatMetric[] ReasonFrom,
    Func<MatchProjection, double?> Probability);

/*
 * Eski StandardMarkets listesinin yerini alır. Model artık bu listeyi görmez; listedeki her seçeneğin olasılığı
 * MatchProjection'dan hesaplanır. Yeni market eklemek için buraya bir satır eklemek yeterlidir.
 * Eski API-Football market id'leri (1, 12, 5, 8, 13, 6) korunur; yeni marketler 100 ve üstünü kullanır.
 * Korner (yalnızca sayı olarak gösterilir), kırmızı kart ("Yok" neredeyse her maçta %80 üstü çıkar) ve penaltı ("Olmaz" çoğu maçta %70 üstü çıkar, listeyi doldurur) bilerek listede yoktur; ikisi de istatistik tablosunda ve sonuç bölümünde gösterilir.
 * Etiketler iki dillidir (Türkçe kısaltmalar: MS = maç sonucu, ÇŞ = çifte şans, KG = karşılıklı gol, İY = ilk yarı, 2Y = ikinci yarı).
 */
public static class ForecastCatalog
{
    public static readonly IReadOnlyList<CatalogOption> Options = Build();

    // Karşılıklı gol grubu (PredictionSelector ayrı alt sınır uygular: Forecast:BttsMinProbability).
    public const string BothTeamsScoreGroup = "BothTeamsScore";

    private static LocalizedText L(string tr, string en) => new(tr, en);

    private static List<CatalogOption> Build()
    {
        var list = new List<CatalogOption>();
        StatMetric[] goals = [StatMetric.HomeGoals, StatMetric.AwayGoals];

        void Add(int marketId, string market, string group, StatMetric[] reasonFrom,
            params (string Selection, LocalizedText Label, Func<MatchProjection, double?> Probability)[] options)
        {
            for (var i = 0; i < options.Length; i++)
            {
                var o = options[i];
                list.Add(new CatalogOption($"{marketId}.{i + 1}", marketId, market, o.Selection, o.Label, group, reasonFrom, o.Probability));
            }
        }

        // Her çizgi için önce Üst, sonra Alt seçeneği eklenir. Türkçe: "İY 1.5 Üst", İngilizce: "HT Over 1.5".
        void AddLines(int marketId, string market, StatMetric metric, string trPrefix, string enPrefix, params decimal[] lines)
        {
            var options = lines.SelectMany(line =>
            {
                // Türkçe kültürde "1,5" yazılmasın diye kültürden bağımsız biçim.
                var text = line.ToString(CultureInfo.InvariantCulture);

                return new (string, LocalizedText, Func<MatchProjection, double?>)[]
                {
                    ($"Over {text}", L($"{trPrefix}{text} Üst", $"{enPrefix}Over {text}"),
                        p => p.Over(metric, line)),
                    ($"Under {text}", L($"{trPrefix}{text} Alt", $"{enPrefix}Under {text}"),
                        p => 1 - p.Over(metric, line)),
                };
            }).ToArray();
            Add(marketId, market, metric.ToString(), [metric], options);
        }

        Add(1, "Match Winner", "MatchWinner", goals,
            ("Home", L("MS 1", "FT 1"), p => p.Result.Home),
            ("Draw", L("MS X", "FT X"), p => p.Result.Draw),
            ("Away", L("MS 2", "FT 2"), p => p.Result.Away));

        Add(12, "Double Chance", "DoubleChance", goals,
            ("Home/Draw", L("ÇŞ 1X", "DC 1X"), p => p.Result.Home + p.Result.Draw),
            ("Home/Away", L("ÇŞ 12", "DC 12"), p => p.Result.Home + p.Result.Away),
            ("Draw/Away", L("ÇŞ X2", "DC X2"), p => p.Result.Draw + p.Result.Away));

        AddLines(5, "Goals Over/Under", StatMetric.TotalGoals, "", "", 1.5m, 2.5m, 3.5m);

        Add(8, "Both Teams Score", BothTeamsScoreGroup, goals,
            ("Yes", L("KG Var", "BTTS Yes"), p => p.BothTeamsScore),
            ("No", L("KG Yok", "BTTS No"), p => 1 - p.BothTeamsScore));

        Add(13, "First Half Winner", "FirstHalfWinner", [StatMetric.FirstHalfGoals],
            ("Home", L("İY 1", "HT 1"), p => p.FirstHalf?.Home),
            ("Draw", L("İY X", "HT X"), p => p.FirstHalf?.Draw),
            ("Away", L("İY 2", "HT 2"), p => p.FirstHalf?.Away));

        // İlk yarıda gol olur / olmaz (İY 0.5 Üst / Alt): ayrı grupta, İY 1.5 ile birlikte seçilebilir (önceden aynı gruptaydı,
        // çoğu maçta "İY 1.5 Alt" seçilip bu pazar listeye girmiyordu). Pazar ve seçim adları sonuçlandırma için aynı kalır.
        Add(106, "Goals Over/Under First Half", "FirstHalfGoal", [StatMetric.FirstHalfGoals],
            ("Over 0.5", L("İY gol olur", "HT goal: Yes"), p => p.Over(StatMetric.FirstHalfGoals, 0.5m)),
            ("Under 0.5", L("İY gol olmaz", "HT goal: No"), p => 1 - p.Over(StatMetric.FirstHalfGoals, 0.5m)));
        AddLines(6, "Goals Over/Under First Half", StatMetric.FirstHalfGoals, "İY ", "HT ", 1.5m);
        AddLines(105, "Goals Over/Under Second Half", StatMetric.SecondHalfGoals, "2Y ", "2H ", 0.5m, 1.5m);
        AddLines(103, "Home Team Goals", StatMetric.HomeGoals, "Ev ", "Home ", 0.5m, 1.5m);
        AddLines(104, "Away Team Goals", StatMetric.AwayGoals, "Dep ", "Away ", 0.5m, 1.5m);
        AddLines(102, "Yellow Cards Over/Under", StatMetric.YellowCards, "Sarı kart ", "Yellow cards ", 3.5m, 4.5m, 5.5m);

        return list;
    }
}
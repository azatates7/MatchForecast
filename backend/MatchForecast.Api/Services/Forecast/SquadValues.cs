using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Kulüplerin toplam kadro piyasa değeri (euro), statik dosyadan: Data/squad-values.json (derlemeye gömülü kaynak).
 * - Yalnızca UEFA turnuvalarında (lig adında "UEFA") kullanılır: farklı liglerden takımların genel kalite farkını gösterir.
 *   Değer tahmin prompt'una (form satırı) ve ekrana (takım adının altı, Maç bağlamı) girer. AI / arama çağrısı yok.
 * - Eşleştirme takım adıyla (Normalize): büyük-küçük harf, Türkçe / aksanlı harfler, noktalama, FC / SC / AC gibi ekler
 *   ve yıllar (1899, 05) yok sayılır; API-Football adı farklıysa dosyada aliases'a eklenir. Bulunamayan takımda değer yok.
 * - Dosya elle güncellenir; değişiklik yeniden derleme / dağıtımla gelir. Önbellekteki tahminler gösterilirken de uygulanır
 *   (ForecastService), yeni değer için tahminin yeniden üretilmesi gerekmez.
 */
public static class SquadValues
{
    private const string ResourceName = "MatchForecast.Api.Data.squad-values.json";

    // Ad karşılaştırmasında yok sayılan kısaltma / ekler (kulüp türü, şirket eki).
    private static readonly HashSet<string> Noise =
    [
        "fc", "cf", "ac", "as", "sc", "sv", "afc", "rc", "ssc", "acf", "ss", "us", "cd", "ud", "rcd", "ca", "sco", "ogc",
        "losc", "aj", "bc", "cfc", "sk", "fk", "kv", "club", "calcio", "estac", "de", "the"
    ];

    private static readonly Lazy<IReadOnlyDictionary<string, long>> Values = new(Load);

    private sealed record FileTeam(string Name, long Eur, string[]? Aliases);
    private sealed record FileLeague(string League, FileTeam[] Teams);
    private sealed record FileRoot(FileLeague[] Leagues);

    public static bool IsUefaCompetition(MatchSummary match) =>
        match.League.Contains("UEFA", StringComparison.OrdinalIgnoreCase);

    public static long? Find(string team) =>
        Values.Value.TryGetValue(Normalize(team), out var eur) ? eur : null;

    // Takım sayısı (test / tanılama için).
    public static int Count => Values.Value.Count;

    /*
     * UEFA maçında iki takımın kadro değerini rapordaki form satırlarına yazar; takımın form satırı yoksa yalnızca değeri
     * taşıyan satır eklenir (ev sahibi önce). UEFA dışı maçta ya da iki takım da dosyada yoksa rapor olduğu gibi döner.
     */
    public static AbsenceReport? Apply(MatchSummary match, AbsenceReport? report)
    {
        if (!IsUefaCompetition(match))
            return report;
        var (home, away) = (Find(match.HomeTeam), Find(match.AwayTeam));
        if (home is null && away is null)
            return report;

        var form = (report?.Form ?? []).ToList();
        void Set(string team, long? eur, bool isHome)
        {
            if (eur is null)
                return;
            var i = form.FindIndex(f => f.Team == team);
            if (i >= 0)
                form[i] = form[i] with { SquadValueEur = eur };
            else
                form.Insert(Math.Min(isHome ? 0 : 1, form.Count), new TeamForm(team, null, null, null, null, null, SquadValueEur: eur));
        }
        Set(match.HomeTeam, home, true);
        Set(match.AwayTeam, away, false);
        return (report ?? AbsenceReport.UnavailableReport()) with { Form = form };
    }

    public static string Normalize(string name)
    {
        var decomposed = name.Replace('ı', 'i').Replace('İ', 'I').Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }
        var words = sb.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !Noise.Contains(w) && !w.All(char.IsDigit));
        return string.Join(' ', words);
    }

    private static IReadOnlyDictionary<string, long> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException($"Embedded resource {ResourceName} not found.");
        var root = JsonSerializer.Deserialize<FileRoot>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                   ?? throw new InvalidOperationException("squad-values.json is empty.");
        var map = new Dictionary<string, long>();
        foreach (var team in root.Leagues.SelectMany(l => l.Teams))
            foreach (var name in (team.Aliases ?? []).Prepend(team.Name))
                map.TryAdd(Normalize(name), team.Eur);
        return map;
    }
}
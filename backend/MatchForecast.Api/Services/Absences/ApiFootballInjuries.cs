using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Absences;

/*
 * API-Football'un maça özel eksik listesi (/injuries?fixture=) Gemini aramasını tamamlar. Gemini web aramasında
 * sarı kart cezası gibi küçük haberleri kaçırabiliyor; API'deki kayıt kulübün / federasyonun açıklamasından gelir.
 * - Durum: "Missing Fixture" + kart / ceza gerekçesi → Suspended; diğer "Missing Fixture" → Injured; "Questionable" → Doubtful.
 * - Birleştirme: Gemini'nin bulduğu oyuncu korunur (gerekçesi daha ayrıntılı); API'de cezalı görünen oyuncu Gemini'de
 *   başka durumdaysa Suspended yapılır (ceza kesindir). Gemini'de olmayan oyuncu eklenir. Eşleştirme kadro numarasıyla,
 *   yoksa adla (SquadMatcher: "D. Saba" ~ "Dia Saba").
 * - Prompt: API'deki liste Gemini'ye de verilir; muhtemel 11'e bu oyuncuları koymaz.
 */
public static class ApiFootballInjuries
{
    /// <summary>
    /// API kayıtlarını maçın takımlarına göre eksik oyuncuya çevirir; kadrodaki oyuncuyla eşleşirse mevki, numara ve fotoğraf eklenir.
    /// </summary>
    /// <param name="injuries">API-Football'un maça özel eksik listesi.</param>
    /// <param name="match">Maç (takım numaraları HomeTeamId / AwayTeamId ile eşlenir).</param>
    /// <param name="teamSquads">Takım adı → kadro.</param>
    /// <returns>Maçın takımlarına ait eksik oyuncular; takımı eşleşmeyen kayıt atlanır.</returns>
    public static IReadOnlyList<TeamAbsence> ToAbsences(IReadOnlyList<FixtureInjury> injuries, MatchSummary match,
        IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> teamSquads)
    {
        var result = new List<TeamAbsence>();
        foreach (var i in injuries)
        {
            var team = i.TeamId == match.HomeTeamId ? match.HomeTeam : i.TeamId == match.AwayTeamId ? match.AwayTeam : null;
            if (team is null)
                continue;

            var (status, reason) = Describe(i);
            var squad = teamSquads.TryGetValue(team, out var s) ? s : [];
            result.Add(SquadMatcher.Enrich(new TeamAbsence(team, i.Player, status, reason), i.PlayerId, squad));
        }

        return result;
    }

    /// <summary>
    /// Gemini'nin listesine API'deki eksikleri ekler (kurallar dosya başında).
    /// </summary>
    /// <param name="gemini">Gemini aramasından çıkan eksikler.</param>
    /// <param name="api">API-Football'dan gelen eksikler (ToAbsences).</param>
    /// <returns>Birleşmiş liste; Gemini'nin sırası korunur, API'den gelen yeni oyuncular sona eklenir.</returns>
    public static IReadOnlyList<TeamAbsence> Merge(IReadOnlyList<TeamAbsence> gemini, IReadOnlyList<TeamAbsence> api)
    {
        var result = gemini.ToList();
        foreach (var a in api)
        {
            var index = result.FindIndex(g => g.Team == a.Team && Same(g, a));
            if (index < 0)
                result.Add(a);
            else if (a.Status == TeamAbsence.Suspended && result[index].Status != TeamAbsence.Suspended)
                result[index] = result[index] with { Status = TeamAbsence.Suspended, Reason = a.Reason };
        }

        return result;
    }

    /// <summary>
    /// Gemini'ye verilen bilgi satırları ("API-Football'a göre: Amed SK – D. Saba: Sarı kart cezası"); liste boşsa boş metin.
    /// </summary>
    /// <param name="api">API-Football'dan gelen eksikler.</param>
    /// <returns>Prompt'a eklenecek metin.</returns>
    public static string Prompt(IReadOnlyList<TeamAbsence> api)
    {
        if (api.Count == 0)
            return "";

        var lines = api.Select(a => $"- {a.Team} – {a.Player}: {a.Status} ({a.Reason.Tr})");

        return "API-Football'un bu maç için kayıtlı eksik listesi (kulüp / federasyon açıklaması; players listesine al, "
            + "Suspended / Injured olanları muhtemel 11'e koyma):\n" + string.Join("\n", lines);
    }

    // Aynı oyuncu: kadro numarası eşitse; değilse ad eşleşmesi (Gemini listesi tek kişilik "kadro" gibi aranır).
    private static bool Same(TeamAbsence g, TeamAbsence a)
    {
        if (g.PlayerId is { } gid && a.PlayerId is { } aid)
            return gid == aid;

        return SquadMatcher.Find(a.Player, null, [new SquadPlayer(0, g.Player, null, null, null)]) is not null;
    }

    private static (string Status, LocalizedText Reason) Describe(FixtureInjury i)
    {
        var reason = i.Reason ?? "";
        if (string.Equals(i.Type, FixtureInjury.Questionable, StringComparison.OrdinalIgnoreCase))
            return (TeamAbsence.Doubtful, LocalizedText.Of("Şüpheli", string.IsNullOrEmpty(reason) ? "Doubtful" : reason));

        if (reason.Contains("yellow", StringComparison.OrdinalIgnoreCase))
            return (TeamAbsence.Suspended, LocalizedText.Of("Sarı kart cezası", "Yellow card suspension"));

        if (reason.Contains("red card", StringComparison.OrdinalIgnoreCase))
            return (TeamAbsence.Suspended, LocalizedText.Of("Kırmızı kart cezası", "Red card suspension"));

        if (reason.Contains("suspend", StringComparison.OrdinalIgnoreCase))
            return (TeamAbsence.Suspended, LocalizedText.Of("Cezalı", "Suspended"));

        return (TeamAbsence.Injured, LocalizedText.Of(InjuryTr(reason), string.IsNullOrEmpty(reason) ? "Injured" : reason));
    }

    // Sık gelen gerekçelerin Türkçesi; tanınmayan için genel ifade.
    private static string InjuryTr(string reason)
    {
        var r = reason.ToLowerInvariant();

        return r switch
        {
            _ when r.Contains("knee") => "Diz sakatlığı",
            _ when r.Contains("hamstring") => "Arka adale sakatlığı",
            _ when r.Contains("muscle") || r.Contains("thigh") || r.Contains("calf") || r.Contains("groin") => "Kas sakatlığı",
            _ when r.Contains("ankle") => "Ayak bileği sakatlığı",
            _ when r.Contains("foot") => "Ayak sakatlığı",
            _ when r.Contains("back") => "Bel sakatlığı",
            _ when r.Contains("shoulder") => "Omuz sakatlığı",
            _ when r.Contains("illness") || r.Contains("virus") => "Hastalık",
            _ => "Sakatlık"
        };
    }
}
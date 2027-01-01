using System.Text.Json;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Absences;

/*
 * Takımların bu sezonki penaltıları. Bzzoiro atılan penaltıyı vermez; oyuncu istatistiğinde yoksa eksik oyuncu aramasıyla aynı istekte sorulur.
 * Bulunamayan ya da tutarsız sayı null kalır; bilinmeyen penaltı ekranda ve prompt'ta yazılmaz.
 */
public static class PenaltyResearch
{
    private const int MaxPenalties = 40;
    private const int MaxNameLength = 60;

    /// <summary>
    /// Oyuncu istatistiği takımın penaltı gollerini içeriyor mu.
    /// </summary>
    /// <param name="players">Takımın oyuncularının sezon istatistiği.</param>
    /// <returns>En az bir oyuncuda sayı varsa true.</returns>
    public static bool IsKnown(IReadOnlyList<PlayerSeasonStats> players) => players.Any(p => p.PenaltiesScored is not null);

    /// <summary>
    /// Araştırma isteğine eklenen bölüm.
    /// </summary>
    /// <param name="teams">Penaltısı bilinmeyen takımlar.</param>
    /// <returns>İstek metni; takım yoksa boş.</returns>
    public static string Prompt(IReadOnlyList<string> teams) => teams.Count == 0
        ? ""
        : $$"""
        Penaltılar: şu takımların bu sezon tüm resmi maçlarda kullandığı penaltıları da bul: {{string.Join(", ", teams.Select(t => $"\"{t}\""))}}. Cevaptaki JSON'a şu alanı ekle:
        "penalties": [ { "team": "...", "scored": 4, "missed": 1, "taker": "...", "takerGoals": 3 } ]
        scored atılan, missed kaçırılan penaltıdır; maç sonundaki seri penaltı atışlarını sayma. taker takımın birinci penaltıcısı, takerGoals onun bu sezon penaltıdan attığı goldür.
        Yalnızca kaynakta açıkça yazan sayıyı yaz; geçen sezonun sayısını yazma, tahmin etme. Bulamadığın alanı null yaz, hiçbir şey bulamadığın takımı listeye ekleme.
        """;

    /// <summary>
    /// Model cevabındaki penalties; tanınmayan takım, sayısı olmayan ve sınır dışı satır atılır.
    /// </summary>
    /// <param name="raw">Model cevabındaki penalties.</param>
    /// <param name="resolve">Cevaptaki takım adını fikstürdeki ada çevirir; tanınmıyorsa null.</param>
    /// <returns>Takımların penaltıları; alan yoksa ya da bozuksa boş.</returns>
    public static IReadOnlyList<TeamPenalties> Parse(JsonElement? raw, Func<string?, string?> resolve)
    {
        if (raw is not { ValueKind: JsonValueKind.Array } list)
            return [];

        var result = new List<TeamPenalties>();
        foreach (var item in list.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object))
        {
            if (resolve(Text(item, "team")) is not { } team || Count(item, "scored") is not { } scored)
                continue;

            var taker = Text(item, "taker") is { Length: <= MaxNameLength } name ? name : null;
            var takerGoals = taker is not null && Count(item, "takerGoals") is { } goals && goals <= scored ? goals : (int?)null;
            result.Add(new TeamPenalties(team, scored, Count(item, "missed"), taker, takerGoals));
        }

        return result.DistinctBy(p => p.Team).ToList();
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()?.Trim() is { Length: > 0 } text ? text : null;

    private static int? Count(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count is >= 0 and <= MaxPenalties ? count : null;
}

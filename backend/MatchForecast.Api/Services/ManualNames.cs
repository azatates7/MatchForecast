using System.Reflection;
using System.Text.Json;
using MatchForecast.Api.Services.Forecast;

namespace MatchForecast.Api.Services;

/*
 * Elle düzeltilen kulüp adları, statik dosyadan: Data/manual-names.json (derlemeye gömülü kaynak; SquadValues gibi).
 * - teams: Transfermarkt'ta adı farklı ya da reep eşleştirmesinde olmayan kulüp ("Amed" => "Amed SK", 12382). API-Football numarası ya da adlardan biri eşleşirse kullanılır; veritabanındaki eşleştirmeden önce bakılır.
 * - Adlar SquadValues.Normalize ile karşılaştırılır (büyük-küçük harf, Türkçe / aksanlı harf, FC / SK gibi ekler önemsiz).
 * - Dosya elle güncellenir; değişiklik yeniden derleme / dağıtımla gelir.
 */
public static class ManualNames
{
    private const string ResourceName = "MatchForecast.Api.Data.manual-names.json";

    public sealed record Team(string[] Names, int? ApiFootballId, int TransfermarktId, string TransfermarktName);
    private sealed record FileRoot(Team[]? Teams);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly Lazy<FileRoot> Data = new(Load);

    /// <summary>
    /// Kulübün elle girilmiş Transfermarkt karşılığı.
    /// </summary>
    /// <param name="apiFootballId">API-Football kulüp numarası (0: bilinmiyor).</param>
    /// <param name="name">Ekrandaki kulüp adı.</param>
    /// <returns>Eşleşen kayıt; yoksa null.</returns>
    public static Team? FindTeam(int apiFootballId, string? name)
    {
        var teams = Data.Value.Teams ?? [];
        var key = string.IsNullOrWhiteSpace(name) ? null : SquadValues.Normalize(name);

        return teams.FirstOrDefault(t => apiFootballId > 0 && t.ApiFootballId == apiFootballId)
            ?? (key is null ? null : teams.FirstOrDefault(t => t.Names.Any(n => SquadValues.Normalize(n) == key)));
    }

    private static FileRoot Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException($"Embedded resource {ResourceName} not found.");

        return JsonSerializer.Deserialize<FileRoot>(stream, JsonOptions)
               ?? throw new InvalidOperationException("manual-names.json is empty.");
    }
}
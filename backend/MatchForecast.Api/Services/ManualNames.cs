using System.Reflection;
using System.Text.Json;
using MatchForecast.Api.Services.Forecast;

namespace MatchForecast.Api.Services;

/*
 * Elle düzeltilen adlar, statik dosyadan: Data/manual-names.json (derlemeye gömülü kaynak; SquadValues gibi).
 * - coaches: API-Football'un açamadığı kısaltılmış teknik direktör adı ("B. Yılmaz" => "Burak Yılmaz"). Yalnızca takım ve kısaltma birlikte eşleşirse uygulanır; hoca değişince resmi 11'deki kısaltma da değişir, kayıt kendiliğinden devre dışı kalır.
 *   transfermarktId varsa hoca adı Transfermarkt profiline gider (LinksController).
 * - teams: Transfermarkt'ta adı farklı ya da reep eşleştirmesinde olmayan kulüp ("Amed" => "Amed SK", 12382). API-Football numarası ya da adlardan biri eşleşirse kullanılır; veritabanındaki eşleştirmeden önce bakılır.
 * - Adlar SquadValues.Normalize ile karşılaştırılır (büyük-küçük harf, Türkçe / aksanlı harf, FC / SK gibi ekler önemsiz).
 * - Dosya elle güncellenir; değişiklik yeniden derleme / dağıtımla gelir.
 */
public static class ManualNames
{
    private const string ResourceName = "MatchForecast.Api.Data.manual-names.json";

    public sealed record Coach(string Team, string Short, string Name, int? TransfermarktId);
    public sealed record Team(string[] Names, int? ApiFootballId, int TransfermarktId, string TransfermarktName);
    private sealed record FileRoot(Coach[]? Coaches, Team[]? Teams);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly Lazy<FileRoot> Data = new(Load);

    /// <summary>
    /// Kısaltılmış hoca adının elle girilmiş tam hali.
    /// </summary>
    /// <param name="team">Fikstürdeki takım adı.</param>
    /// <param name="coach">Kaynaklardan gelen ad ("B. Yılmaz").</param>
    /// <returns>Takım ve kısaltma eşleşirse tam ad; yoksa null.</returns>
    public static string? CoachName(string team, string? coach)
    {
        if (string.IsNullOrWhiteSpace(coach))
            return null;

        var key = SquadValues.Normalize(team);

        return (Data.Value.Coaches ?? [])
            .FirstOrDefault(c => SquadValues.Normalize(c.Team) == key && string.Equals(c.Short.Trim(), coach.Trim(), StringComparison.OrdinalIgnoreCase))
            ?.Name;
    }

    /// <summary>
    /// Hocanın elle girilmiş Transfermarkt numarası (tam adla ya da kısaltmayla).
    /// </summary>
    /// <param name="name">Ekrandaki hoca adı.</param>
    /// <returns>Numara; kayıt yoksa null.</returns>
    public static int? CoachTransfermarktId(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : (Data.Value.Coaches ?? []).FirstOrDefault(c =>
                c.TransfermarktId is not null
                && (string.Equals(c.Name, name.Trim(), StringComparison.OrdinalIgnoreCase) || string.Equals(c.Short, name.Trim(), StringComparison.OrdinalIgnoreCase)))
                ?.TransfermarktId;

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
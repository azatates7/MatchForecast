using System.Text.Json;
using MatchForecast.Api.Options;
using Microsoft.Extensions.Options;
using MatchForecast.Infrastructure.Options;

namespace MatchForecast.Api.Services.Accuracy;

/// <summary>
/// Bir maçın sonuç bilgisi (API-Football); tahmin isabetini hesaplamak için kullanılır.
/// </summary>
/// <param name="FixtureId">API-Football maç numarası.</param>
/// <param name="Status">API-Football durum kodu (ör. "FT", "AET", "PST").</param>
/// <param name="HomeGoals">Normal süre (90 dk) skoru; maç oynanmadıysa (ertelendi, iptal) null.</param>
/// <param name="AwayGoals">Normal süre (90 dk) skoru (deplasman); maç oynanmadıysa null.</param>
/// <param name="HalfTimeHomeGoals">İlk yarı skoru (ev sahibi); yoksa null.</param>
/// <param name="HalfTimeAwayGoals">İlk yarı skoru (deplasman); yoksa null.</param>
/// <param name="HomeYellowCards">Normal süredeki sarı kart; ne istatistik ne de kart olayı varsa null.</param>
/// <param name="AwayYellowCards">Normal süredeki sarı kart (deplasman); ne istatistik ne de kart olayı varsa null.</param>
public sealed record FixtureResult(int FixtureId, string Status, int? HomeGoals, int? AwayGoals, int? HalfTimeHomeGoals, int? HalfTimeAwayGoals,
    int? HomeYellowCards = null, int? AwayYellowCards = null);

public interface IMatchResultProvider
{
    /// <summary>
    /// En fazla 20 maçın güncel durumunu ve skorunu tek istekte döndürür.
    /// Sağlayıcıda bulunamayan maç listede olmaz.
    /// </summary>
    Task<IReadOnlyList<FixtureResult>> GetResultsAsync(IReadOnlyCollection<int> fixtureIds, CancellationToken cancellationToken);
}

/*
 * API-Football fixtures?ids=1-2-3 (en fazla 20 id). Fikstür listesini sağlayan IOddsProvider'dan ayrı bir arayüzdür.
 * Skor kaynağı score.fulltime / score.halftime: uzatmalı (AET) ve penaltılı (PEN) maçlarda da 90 dakikanın skorudur;
 * "goals" alanı uzatma gollerini de içerdiği için kullanılmaz.
 * Sarı kartlar: ids ile yapılan sorguda her maçın "statistics" ve "events" dizileri de gelir (ek istek yok). Önce istatistik okunur; istatistik yoksa (kupa maçları, küçük ligler) ya da maç uzatmaya gittiyse (istatistik 90 dakikaya ayrılamaz) kartlar olaylardan, 90. dakikaya kadar sayılır. İkisi de yoksa null; sonuç toplama işi maçı yeniden sorar.
 */
public sealed class ApiFootballResultProvider(HttpClient http, IOptions<OddsProviderOptions> options, ILogger<ApiFootballResultProvider> logger)
    : IMatchResultProvider
{
    public const int MaxIdsPerRequest = 20;

    public async Task<IReadOnlyList<FixtureResult>> GetResultsAsync(IReadOnlyCollection<int> fixtureIds, CancellationToken cancellationToken)
    {
        if (fixtureIds.Count == 0)
            return [];

        if (fixtureIds.Count > MaxIdsPerRequest)
            throw new ArgumentException($"API-Football accepts at most {MaxIdsPerRequest} ids per request.", nameof(fixtureIds));

        var timeZone = Uri.EscapeDataString(options.Value.Timezone);
        using var res = await http.GetAsync($"fixtures?ids={string.Join('-', fixtureIds)}&timezone={timeZone}", cancellationToken);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"API-Football returned HTTP {(int)res.StatusCode} for results.", null, res.StatusCode);

        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);

        // Hatalar (kota, plan kısıtı) 200 ile "errors" alanında döner.
        if (doc.RootElement.TryGetProperty("errors", out var errors)
            && (errors.ValueKind == JsonValueKind.Object ? errors.EnumerateObject().Any() : errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0))
        {
            logger.LogWarning("API-Football results error: {Errors}", errors.GetRawText());
            throw new InvalidOperationException($"API-Football error: {errors.GetRawText()}");
        }

        return doc.RootElement.GetProperty("response").EnumerateArray().Select(Parse).ToList();
    }

    public static FixtureResult Parse(JsonElement item)
    {
        var fixture = item.GetProperty("fixture");
        var score = item.TryGetProperty("score", out var s) ? s : default;
        var status = fixture.GetProperty("status").GetProperty("short").GetString() ?? "";
        // İstatistik uzatmayı 90 dakikadan ayırmaz; uzatmaya giden maçta yalnızca olaylar kullanılır.
        var (homeStats, awayStats) = status is "FT" ? (YellowCards(item, "home"), YellowCards(item, "away")) : (null, null);
        var (homeCards, awayCards) = homeStats is not null && awayStats is not null
            ? (homeStats, awayStats)
            : status is "FT" or "AET" or "PEN" ? EventYellowCards(item) : (null, null);

        return new FixtureResult(
            fixture.GetProperty("id").GetInt32(),
            status,
            Goal(score, "fulltime", "home"),
            Goal(score, "fulltime", "away"),
            Goal(score, "halftime", "home"),
            Goal(score, "halftime", "away"),
            homeCards,
            awayCards);
    }

    // Olaylardaki sarı kartlar (90. dakikaya kadar). Hiç kart olayı yoksa kart verisi gelmemiş olabilir => null.
    private static (int? Home, int? Away) EventYellowCards(JsonElement item)
    {
        if (!item.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array || !item.TryGetProperty("teams", out var teams))
            return (null, null);

        var (homeId, awayId) = (Number(teams, "home", "id"), Number(teams, "away", "id"));
        var (home, away, any) = (0, 0, false);
        foreach (var e in events.EnumerateArray())
        {
            if (Text(e, "type") != "Card" || Number(e, "time", "elapsed") is not { } minute || minute > 90)
                continue;

            any = true;
            if (Text(e, "detail") != "Yellow Card" || Number(e, "team", "id") is not { } team)
                continue;

            if (team == homeId)
                home++;
            else if (team == awayId)
                away++;
        }

        return any ? (home, away) : (null, null);
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Number(JsonElement item, string parent, string name) =>
        item.TryGetProperty(parent, out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt32()
            : null;

    // statistics[] içinden takımın (teams.home/away.id) "Yellow Cards" değeri. Kart görmeyen takımda değer null gelir => 0.
    // İstatistik hiç yoksa (küçük ligler) null.
    private static int? YellowCards(JsonElement item, string side)
    {
        if (!item.TryGetProperty("statistics", out var stats) || stats.ValueKind != JsonValueKind.Array || stats.GetArrayLength() == 0)
            return null;

        if (!item.TryGetProperty("teams", out var teams) || !teams.TryGetProperty(side, out var team)
            || !team.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number)

            return null;

        var teamId = idEl.GetInt32();

        foreach (var entry in stats.EnumerateArray())
        {
            if (!entry.TryGetProperty("team", out var t) || !t.TryGetProperty("id", out var tid)
                || tid.ValueKind != JsonValueKind.Number || tid.GetInt32() != teamId)
                continue;

            if (!entry.TryGetProperty("statistics", out var list) || list.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var stat in list.EnumerateArray())
            {
                if (stat.TryGetProperty("type", out var type) && type.GetString() == "Yellow Cards")
                {
                    if (!stat.TryGetProperty("value", out var v))
                        return null;

                    return v.ValueKind switch
                    {
                        JsonValueKind.Number => v.GetInt32(),
                        JsonValueKind.Null => 0,
                        JsonValueKind.String when int.TryParse(v.GetString(), out var n) => n,
                        _ => null
                    };
                }
            }

            return null; // Takımın istatistiği var ama sarı kart satırı yok
        }

        return null;
    }

    private static int? Goal(JsonElement score, string period, string side) =>
        score.ValueKind == JsonValueKind.Object
        && score.TryGetProperty(period, out var p) && p.ValueKind == JsonValueKind.Object
        && p.TryGetProperty(side, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt32()
            : null;
}
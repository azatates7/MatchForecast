using System.Text.Json;
using MatchForecast.Infrastructure.Redis;

namespace MatchForecast.Infrastructure.Referees;

/// <summary>
/// Hakem fotoğrafı ve kaynağı (Wikimedia Commons). Url: görsel; SourcePage: lisans / atıf sayfası.
/// </summary>
public sealed record RefereePhoto(string Url, string SourcePage);

public interface IRefereePhotoProvider
{
    // Bulunamazsa ya da kaynağa ulaşılamazsa null (fail-open: hakem bölümü fotoğrafsız gösterilir).
    Task<RefereePhoto?> GetAsync(string refereeName, CancellationToken cancellationToken);
}

/*
 * Hakem fotoğrafı Wikidata'dan: API-Football ve kullandığımız diğer kaynaklar hakem görseli vermiyor.
 * 1) wbsearchentities ile ad aranır (önce İngilizce, sonra Türkçe etiketler); açıklamasında "referee" / "hakem" geçen ilk sonuç alınır (aynı adlı futbolcu ya da başka kişi seçilmesin).
 * 2) wbgetentities ile o kişinin "görsel" (P18) özelliği okunur => Wikimedia Commons dosyası.
 * Görseller serbest lisanslıdır (çoğu CC BY-SA); atıf için Commons dosya sayfası da döner, arayüz görsele bağlar.
 * Yalnızca Wikipedia'da sayfası ve fotoğrafı olan (genelde üst düzey) hakemler bulunur; diğerlerinde null.
 * Sonuç 30 gün, "bulunamadı" 7 gün önbellekte tutulur; aynı hakem için Wikidata'ya tekrar gidilmez.
 */
public sealed class WikidataRefereePhotoProvider(
    HttpClient http,
    IRedisCacheService cache,
    ILogger<WikidataRefereePhotoProvider> logger) : IRefereePhotoProvider
{
    private const string Api = "https://www.wikidata.org/w/api.php";
    private static readonly TimeSpan FoundTtl = TimeSpan.FromDays(30);
    private static readonly TimeSpan NotFoundTtl = TimeSpan.FromDays(7);

    public async Task<RefereePhoto?> GetAsync(string refereeName, CancellationToken cancellationToken)
    {
        var name = refereeName.Trim();
        if (name.Length < 3)
            return null;

        var key = CacheKeys.RefereePhoto(name);
        var cached = await cache.GetAsync<CachedPhoto>(key);
        if (cached is not null)
            return cached.Photo;

        RefereePhoto? photo;
        try
        {
            var id = await FindRefereeAsync(name, "en", cancellationToken) ?? await FindRefereeAsync(name, "tr", cancellationToken);
            photo = id is null ? null : await GetImageAsync(id, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or Polly.ExecutionRejectedException
                                   && !cancellationToken.IsCancellationRequested)
        {
            // Geçici hata: önbelleğe yazılmaz, bir sonraki görüntülemede yeniden denenir.
            // ExecutionRejectedException: dayanıklılık hattının zaman aşımı (TimeoutRejectedException) ve açık devre (BrokenCircuitException).
            logger.LogWarning(ex, "Referee photo lookup failed for {Referee}.", name);

            return null;
        }

        await cache.SetAsync(key, new CachedPhoto(photo), photo is null ? NotFoundTtl : FoundTtl);

        return photo;
    }

    private async Task<string?> FindRefereeAsync(string name, string language, CancellationToken cancellationToken)
    {
        var url = $"{Api}?action=wbsearchentities&format=json&type=item&limit=5&language={language}&uselang={language}" +
                  $"&search={Uri.EscapeDataString(name)}";
        using var doc = JsonDocument.Parse(await http.GetStringAsync(url, cancellationToken));
        if (!doc.RootElement.TryGetProperty("search", out var results))
            return null;

        foreach (var r in results.EnumerateArray())
        {
            var description = r.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
            if (IsRefereeDescription(description) && r.TryGetProperty("id", out var id))
                return id.GetString();
        }

        return null;
    }

    private async Task<RefereePhoto?> GetImageAsync(string id, CancellationToken cancellationToken)
    {
        var url = $"{Api}?action=wbgetentities&format=json&props=claims&ids={Uri.EscapeDataString(id)}";
        using var doc = JsonDocument.Parse(await http.GetStringAsync(url, cancellationToken));

        return ParseImage(doc.RootElement, id);
    }

    // "Turkish football referee", "association football referee", "Türk futbol hakemi" => true; "footballer" => false.
    public static bool IsRefereeDescription(string description) =>
        description.Contains("referee", StringComparison.OrdinalIgnoreCase)
        || description.Contains("hakem", StringComparison.OrdinalIgnoreCase);

    // wbgetentities cevabındaki ilk P18 (görsel) => Commons adresleri; yoksa null.
    public static RefereePhoto? ParseImage(JsonElement root, string id)
    {
        if (!root.TryGetProperty("entities", out var entities) || !entities.TryGetProperty(id, out var entity)
            || !entity.TryGetProperty("claims", out var claims) || !claims.TryGetProperty("P18", out var images))

            return null;

        foreach (var claim in images.EnumerateArray())
        {
            if (claim.TryGetProperty("mainsnak", out var snak) && snak.TryGetProperty("datavalue", out var dv)
                && dv.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String
                && v.GetString() is { Length: > 0 } file)
            {
                var name = file.Replace(' ', '_');

                return new RefereePhoto(
                    $"https://commons.wikimedia.org/wiki/Special:FilePath/{Uri.EscapeDataString(name)}?width=160",
                    $"https://commons.wikimedia.org/wiki/File:{Uri.EscapeDataString(name)}");
            }
        }

        return null;
    }

    // "Bulunamadı" da önbelleğe yazılabilsin diye sarmalanır (önbellekte null = kayıt yok).
    private sealed record CachedPhoto(RefereePhoto? Photo);
}
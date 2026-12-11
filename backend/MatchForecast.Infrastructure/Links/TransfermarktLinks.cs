using System.Globalization;
using System.Text;
using MatchForecast.Data.Entity;

namespace MatchForecast.Infrastructure.Links;

/*
 * Transfermarkt adresleri. Profil: "/{ad}/profil/spieler/{id}" (oyuncu), "/{ad}/startseite/verein/{id}" (kulüp),
 * "/{ad}/profil/trainer/{id}" (teknik direktör);
 * sayfayı belirleyen numaradır, ad kısmı okunurluk içindir. Eşleşme yoksa hızlı arama sayfası.
 * Dil: İngilizce arayüzde transfermarkt.com, diğerlerinde transfermarkt.com.tr.
 */
public static class TransfermarktLinks
{
    public static string Host(string? lang) =>
        lang is not null && lang.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "www.transfermarkt.com" : "www.transfermarkt.com.tr";

    public static string ProfileUrl(string kind, int transfermarktId, string? name, string? lang) => kind switch
    {
        TransfermarktLinkKinds.Team => $"https://{Host(lang)}/{Slug(name)}/startseite/verein/{transfermarktId}",
        TransfermarktLinkKinds.Coach => $"https://{Host(lang)}/{Slug(name)}/profil/trainer/{transfermarktId}",
        _ => $"https://{Host(lang)}/{Slug(name)}/profil/spieler/{transfermarktId}"
    };

    public static string SearchUrl(string? name, string? lang) =>
        $"https://{Host(lang)}/schnellsuche/ergebnis/schnellsuche?query={Uri.EscapeDataString(name?.Trim() ?? "")}";

    // Ad anahtarında yok sayılan kulüp kısaltmaları: "FC Barcelona" ~ "Barcelona", "Beşiktaş JK" ~ "Besiktas".
    private static readonly HashSet<string> ClubAffixes =
    [
        "fc", "afc", "cf", "sc", "ac", "as", "ss", "ssc", "cd", "sd", "ud", "rc", "sk", "jk", "fk", "nk", "sv", "vfb", "vfl",
        "tsg", "bsc", "kv", "krc", "rsc", "1", "club", "calcio"
    ];

    // Bu kelimeleri içeren kulüp adı ana takım değildir (kadın, genç, rezerv); adla bulmada elenir.
    private static readonly HashSet<string> NotFirstTeam =
    [
        "women", "woman", "ladies", "w", "wfc", "lfc", "femenino", "feminin", "feminine", "femminile", "frauen", "kadin", "dames",
        "ii", "iii", "b", "reserves", "reserve", "youth", "academy", "junior", "juniors", "primavera", "u15", "u16", "u17", "u18",
        "u19", "u20", "u21", "u22", "u23"
    ];

    /// <summary>Kulüp adı arama anahtarı: "Beşiktaş JK" → "besiktas", "1. FC Köln" → "koln", "Paris Saint-Germain" → "paris saint germain".</summary>
    public static string NameKey(string? name) =>
        string.Join(' ', Slug(name).Split('-', StringSplitOptions.RemoveEmptyEntries).Where(t => !ClubAffixes.Contains(t)));

    /*
     * Aramada denenecek anahtarlar: önce düz anahtar ("Bayern München" → "bayern munchen"), farklıysa Almanca yazımı
     * ("bayern muenchen"; ü→ue, ö→oe, ä→ae, ß→ss). reep'te kulüp adı çoğu zaman İngilizcedir ("FC Bayern Munich"); Almanca
     * biçim kicker / worldfootball kimliklerinden gelen ek adlarda bulunur ("bayern-muenchen").
     */
    public static IReadOnlyList<string> NameKeys(string? name)
    {
        var plain = NameKey(name);
        var german = NameKey((name ?? "").Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue")
            .Replace("Ä", "Ae").Replace("Ö", "Oe").Replace("Ü", "Ue").Replace("ß", "ss"));

        return german == plain ? [plain] : [plain, german];
    }

    /*
     * Ada göre kulüp seçimi (API-Football numarasıyla eşleşme yoksa). Adaylar ad anahtarı key'e eşit olanlar ya da
     * "key " ile başlayanlardır ("Coventry" → "Coventry City"). Tam eşit olan önce gelir; ana takım olmayanlar (kadın,
     * genç, rezerv) elenir. Birden fazla aday kalırsa Transfermarkt numarası en küçük olan (köklü kulüplerin numarası
     * küçüktür: "Inter" → Inter Milan, Inter Turku değil). Aday yoksa null (bağlantı aramaya düşer).
     */
    public static int? PickTeam(IEnumerable<(string NameKey, int TransfermarktId)> candidates, string key)
    {
        if (key.Length < 3)
            return null;

        var list = candidates.ToList();
        var exact = list.Where(c => c.NameKey == key).ToList();
        var pool = exact.Count > 0
            ? exact
            : list.Where(c => c.NameKey.StartsWith(key + " ", StringComparison.Ordinal)
                              && !c.NameKey[(key.Length + 1)..].Split(' ').Any(NotFirstTeam.Contains)).ToList();

        return pool.Count == 0 ? null : pool.Min(c => c.TransfermarktId);
    }

    // "Barış Alper Yılmaz" → "baris-alper-yilmaz"; boşsa "-".
    public static string Slug(string? name)
    {
        var d = (name ?? "").Replace('ı', 'i').Replace('İ', 'I').Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;

            if (char.IsAsciiLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
            else if (sb.Length > 0 && sb[^1] != '-')
                sb.Append('-');
        }
        var slug = sb.ToString().Trim('-');

        return slug.Length == 0 ? "-" : slug;
    }
}
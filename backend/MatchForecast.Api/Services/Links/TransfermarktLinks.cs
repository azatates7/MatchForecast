using System.Globalization;
using System.Text;
using MatchForecast.Data.Entity;

namespace MatchForecast.Api.Services.Links;

/*
 * Transfermarkt adresleri. Profil: "/{ad}/profil/spieler/{id}" (oyuncu), "/{ad}/startseite/verein/{id}" (kulüp); sayfayı belirleyen numaradır, ad kısmı okunurluk içindir. Eşleşme yoksa hızlı arama sayfası.
 * Dil: İngilizce arayüzde transfermarkt.com, diğerlerinde transfermarkt.com.tr.
 */
public static class TransfermarktLinks
{
    public static string Host(string? lang) =>
        lang is not null && lang.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "www.transfermarkt.com" : "www.transfermarkt.com.tr";

    public static string ProfileUrl(string kind, int transfermarktId, string? name, string? lang) =>
        kind == TransfermarktLinkKinds.Team
            ? $"https://{Host(lang)}/{Slug(name)}/startseite/verein/{transfermarktId}"
            : $"https://{Host(lang)}/{Slug(name)}/profil/spieler/{transfermarktId}";

    public static string SearchUrl(string? name, string? lang) =>
        $"https://{Host(lang)}/schnellsuche/ergebnis/schnellsuche?query={Uri.EscapeDataString(name?.Trim() ?? "")}";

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
namespace MatchForecast.Infrastructure.ApiFootball;

/*
 * API-Football ülke adı (İngilizce, ör. hakem alanındaki "Halil Umut Meler, Turkey") => bayrak kodu.
 * Kod API-Football'un bayrak adresiyle aynıdır (media.api-sports.io/flags/{kod}.svg): ISO 3166-1 alfa-2, küçük harf;
 * Birleşik Krallık ülkeleri ayrı (gb-eng, gb-sct, gb-wls, gb-nir). Listede olmayan ülke için null (bayrak gösterilmez).
 * Liste hakem ve lig ülkelerinin çoğunu kapsar; yeni bir ülke görülürse buraya eklenir.
 */
public static class CountryCodes
{
    private static readonly Dictionary<string, string> Codes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Turkey"] = "tr", ["Türkiye"] = "tr", ["England"] = "gb-eng", ["Scotland"] = "gb-sct", ["Wales"] = "gb-wls",
        ["Northern Ireland"] = "gb-nir", ["Spain"] = "es", ["Germany"] = "de", ["Italy"] = "it", ["France"] = "fr",
        ["Netherlands"] = "nl", ["Portugal"] = "pt", ["Belgium"] = "be", ["Switzerland"] = "ch", ["Austria"] = "at",
        ["Denmark"] = "dk", ["Norway"] = "no", ["Sweden"] = "se", ["Finland"] = "fi", ["Iceland"] = "is",
        ["Ireland"] = "ie", ["Poland"] = "pl", ["Czech Republic"] = "cz", ["Czech-Republic"] = "cz", ["Czechia"] = "cz",
        ["Slovakia"] = "sk", ["Hungary"] = "hu", ["Romania"] = "ro", ["Bulgaria"] = "bg", ["Serbia"] = "rs",
        ["Croatia"] = "hr", ["Slovenia"] = "si", ["Bosnia"] = "ba", ["Bosnia and Herzegovina"] = "ba", ["Montenegro"] = "me",
        ["North Macedonia"] = "mk", ["Macedonia"] = "mk", ["Albania"] = "al", ["Kosovo"] = "xk", ["Greece"] = "gr",
        ["Cyprus"] = "cy", ["Malta"] = "mt", ["Israel"] = "il", ["Russia"] = "ru", ["Ukraine"] = "ua", ["Belarus"] = "by",
        ["Moldova"] = "md", ["Georgia"] = "ge", ["Armenia"] = "am", ["Azerbaijan"] = "az", ["Kazakhstan"] = "kz",
        ["Lithuania"] = "lt", ["Latvia"] = "lv", ["Estonia"] = "ee", ["Luxembourg"] = "lu", ["Faroe Islands"] = "fo",
        ["San Marino"] = "sm", ["Andorra"] = "ad", ["Brazil"] = "br", ["Argentina"] = "ar", ["Uruguay"] = "uy",
        ["Paraguay"] = "py", ["Chile"] = "cl", ["Colombia"] = "co", ["Peru"] = "pe", ["Ecuador"] = "ec",
        ["Venezuela"] = "ve", ["Bolivia"] = "bo", ["USA"] = "us", ["United States"] = "us", ["Canada"] = "ca",
        ["Mexico"] = "mx", ["Costa Rica"] = "cr", ["Saudi Arabia"] = "sa", ["Saudi-Arabia"] = "sa", ["Qatar"] = "qa",
        ["United Arab Emirates"] = "ae", ["UAE"] = "ae", ["Iran"] = "ir", ["Egypt"] = "eg", ["Morocco"] = "ma",
        ["Algeria"] = "dz", ["Tunisia"] = "tn", ["South Africa"] = "za", ["Japan"] = "jp", ["South Korea"] = "kr",
        ["Korea Republic"] = "kr", ["China"] = "cn", ["Australia"] = "au", ["New Zealand"] = "nz", ["Uzbekistan"] = "uz"
    };

    public static string? FromName(string? country) =>
        string.IsNullOrWhiteSpace(country) ? null : Codes.GetValueOrDefault(country.Trim());
}
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Guest;

/// <summary>
/// Misafirin görebileceği tek lig (API-Football'daki ülke ve lig adı). Bağlandığı ülkenin birinci ligi PopularLeagues'te varsa o lig, yoksa İngiltere / Premier League; ülke bilinmiyorsa Süper Lig (GuestAccess.LeagueFor).
/// </summary>
public sealed record GuestLeague(string Country, string League)
{
    public static readonly GuestLeague Home = new("Turkey", "Süper Lig");
    public static readonly GuestLeague Default = new("England", "Premier League");

    // CF-IPCountry kodu (ISO 3166-1 alpha-2) => o ülkenin popüler birinci ligi. Yeni lig eklenirse PopularLeagues'te de olmalı: gece analizi yalnızca oradaki ligleri hazırlar.
    public static readonly IReadOnlyDictionary<string, GuestLeague> ByCountry = new Dictionary<string, GuestLeague>(StringComparer.OrdinalIgnoreCase)
    {
        ["TR"] = Home,
        ["GB"] = Default,
        ["DE"] = new("Germany", "Bundesliga"),
        ["NL"] = new("Netherlands", "Eredivisie"),
        ["ES"] = new("Spain", "La Liga"),
        ["IT"] = new("Italy", "Serie A"),
        ["FR"] = new("France", "Ligue 1"),
        ["PT"] = new("Portugal", "Primeira Liga"),
        ["BR"] = new("Brazil", "Serie A"),
        ["AR"] = new("Argentina", "Liga Profesional Argentina"),
        ["US"] = new("USA", "Major League Soccer"),
        ["MX"] = new("Mexico", "Liga MX"),
    };

    // Frontend anahtarı: "Germany / Bundesliga".
    public string Key => $"{Country} / {League}";

    public bool Contains(MatchSummary match) =>
        string.Equals(match.Country, Country, StringComparison.OrdinalIgnoreCase) && string.Equals(match.League, League, StringComparison.OrdinalIgnoreCase);
}

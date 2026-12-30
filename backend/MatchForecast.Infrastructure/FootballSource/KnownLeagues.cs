namespace MatchForecast.Infrastructure.FootballSource;

/*
 * Uygulamada kural bağlanmış ligler (PopularLeagues, LeagueStrength) API-Football adı ve numarasıyla tanınır.
 * Ligin karşılığı önce eşleşen maçlardan öğrenilir (football_links); bu tablo, henüz maçı eşleşmemiş ya da API-Football kapalı olan durum içindir. Yalnızca birebir ad ve ülke eşleşmesi kabul edilir.
 */
public static class KnownLeagues
{
    public sealed record League(int Id, string Country, string Name, params string[] Aliases);

    private static readonly League[] All =
    [
        new(203, "Turkey", "Süper Lig", "Super Lig", "Trendyol Super Lig"),
        new(204, "Turkey", "1. Lig", "TFF 1. Lig", "Trendyol 1. Lig"),
        new(206, "Turkey", "Cup", "Turkiye Kupasi", "Ziraat Turkiye Kupasi", "Turkish Cup"),
        new(39, "England", "Premier League"),
        new(40, "England", "Championship", "EFL Championship"),
        new(41, "England", "League One", "EFL League One"),
        new(42, "England", "League Two", "EFL League Two"),
        new(45, "England", "FA Cup"),
        new(48, "England", "League Cup", "EFL Cup", "Carabao Cup"),
        new(140, "Spain", "La Liga", "LaLiga"),
        new(141, "Spain", "Segunda División", "LaLiga 2", "La Liga 2"),
        new(143, "Spain", "Copa del Rey"),
        new(135, "Italy", "Serie A"),
        new(136, "Italy", "Serie B"),
        new(137, "Italy", "Coppa Italia"),
        new(78, "Germany", "Bundesliga"),
        new(79, "Germany", "2. Bundesliga"),
        new(80, "Germany", "3. Liga"),
        new(81, "Germany", "DFB Pokal"),
        new(61, "France", "Ligue 1"),
        new(62, "France", "Ligue 2"),
        new(66, "France", "Coupe de France"),
        new(88, "Netherlands", "Eredivisie"),
        new(89, "Netherlands", "Eerste Divisie"),
        new(94, "Portugal", "Primeira Liga", "Liga Portugal"),
        new(144, "Belgium", "Jupiler Pro League", "Pro League"),
        new(179, "Scotland", "Premiership", "Scottish Premiership"),
        new(197, "Greece", "Super League 1", "Super League", "Stoiximan Super League"),
        new(2, "World", "UEFA Champions League", "Champions League"),
        new(3, "World", "UEFA Europa League", "Europa League"),
        new(848, "World", "UEFA Europa Conference League", "UEFA Conference League", "Conference League"),
        new(531, "World", "UEFA Super Cup")
    ];

    private static readonly HashSet<string> International =
        new(["", "world", "international", "europe", "south america", "asia", "africa", "north america", "north & central america", "oceania"], StringComparer.OrdinalIgnoreCase);

    public static string Country(string? country) => (country ?? "").Trim() switch
    {
        var c when International.Contains(c) => "World",
        "Türkiye" or "Turkiye" => "Turkey",
        var c => c
    };

    public static League? Find(string name, string country) =>
        All.FirstOrDefault(l => l.Country == Country(country) && l.Aliases.Append(l.Name).Any(a => Plain(a) == Plain(name)));

    public static League? ById(int id) => Array.Find(All, l => l.Id == id);

    // Büyük/küçük harf, aksan ve noktalama farkı önemsenmez.
    private static string Plain(string text) => string.Concat(text.Normalize(System.Text.NormalizationForm.FormD)
        .Select(c => c == 'ı' ? 'i' : char.ToLowerInvariant(c))
        .Where(c => char.IsAsciiLetterOrDigit(c)));
}

using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Form (son 5 resmi maç) API-Football'un oynanmış maçlarından, gösterilen maçın başlama saatine göre hesaplanır:
 * - Last5: başlama saatine kadar (dahil) oynanmış son 5 maç, en yeni önce. Bitmiş maç açılınca maçın kendi sonucu da girer; ileri tarihli maçta öncesindeki 5 maç. Sonradan oynanan maçlar sayılmaz.
 * - LastMatchDate / LastMatchCompetition: bu maçtan ÖNCEKİ son maç (dinlenme süresi için).
 * Diğer alanlar (sıra, iç saha / deplasman ortalamaları: StandingsForm) korunur. API verisi yoksa (istek başarısız, takım numarası bilinmiyor) mevcut form olduğu gibi kalır.
 */
public static class RecentForm
{
    // Saat farkı / yuvarlama payı: başlama saati aynı maç "bu maç" sayılır.
    private static readonly TimeSpan SameMatch = TimeSpan.FromMinutes(30);

    // Seriler en fazla bu kadar maç geriye sayılır.
    private const int StreakMatches = 10;

    public static TeamForm? Apply(TeamForm? current, string team, IReadOnlyList<TeamRecentMatch> recent, DateTimeOffset kickoff)
    {
        var upToMatch = recent.Where(m => m.Kickoff <= kickoff + SameMatch).OrderByDescending(m => m.Kickoff).ToList();
        if (upToMatch.Count == 0)
            return current;

        var recent5 = upToMatch.Take(5).ToList();
        var last5 = string.Concat(recent5.Select(m => m.Result));
        // Rakip / skor yalnızca yeni önbellek kayıtlarında var; biri eksikse prompt harf dizisini yazar.
        IReadOnlyList<TeamRecentMatch>? details = recent5.All(m => m.Opponent is not null && m.GoalsFor is not null) ? recent5 : null;
        var previous = upToMatch.FirstOrDefault(m => m.Kickoff < kickoff - SameMatch);
        var lastDate = previous is null ? current?.LastMatchDate : DateOnly.FromDateTime(previous.Kickoff.ToLocalTime().DateTime);
        var lastCompetition = previous is null ? current?.LastMatchCompetition : previous.Competition;

        return current is null
            ? new TeamForm(team, last5, null, null, null, null, lastDate, lastCompetition, Recent: details)
            : current with { Last5 = last5, LastMatchDate = lastDate, LastMatchCompetition = lastCompetition, Recent = details };
    }

    /// <summary>
    /// Maç öncesi saha formu ve seriler; gerekçe kartı ("neden favori ?") için.
    /// Bitmiş maç açılsa da maçın kendisi sayılmaz.
    /// Saha formu yalnızca lig maçlarından hesaplanır (kupa ve Avrupa maçları karışmaz; ekranda "lig maçı" yazar), seriler tüm resmi maçlardan.
    /// </summary>
    /// <param name="current">Takımın mevcut form satırı; null ise yalnızca adla oluşturulur.</param>
    /// <param name="team">Takımın fikstürdeki adı.</param>
    /// <param name="isHome">Takım bu maçta ev sahibiyse true (saha formu iç saha maçlarından).</param>
    /// <param name="recent">Takımın oynanmış maçları (API-Football, son 20; seriler için son 10).</param>
    /// <param name="kickoff">Bu maçın başlama zamanı.</param>
    /// <returns>VenueForm ve Streaks doldurulmuş form; bu maçtan önce maç yoksa current.</returns>
    public static TeamForm? ApplyStreaks(TeamForm? current, string team, bool isHome, IReadOnlyList<TeamRecentMatch> recent, DateTimeOffset kickoff)
    {
        var before = recent.Where(m => m.Kickoff < kickoff - SameMatch).OrderByDescending(m => m.Kickoff).ToList();
        if (before.Count == 0)
            return current;

        var venue = string.Concat(before.Where(m => m.IsHome == isHome && m.IsLeague == true).Take(5).Select(m => m.Result));
        int Streak(Func<TeamRecentMatch, bool> holds) => before.Take(StreakMatches).TakeWhile(holds).Count();
        var streaks = new FormStreaks(
            Wins: Streak(m => m.Result == "W"),
            Unbeaten: Streak(m => m.Result != "L"),
            Scoring: Streak(m => m.GoalsFor > 0),
            CleanSheets: Streak(m => m.GoalsAgainst == 0),
            Winless: Streak(m => m.Result != "W"),
            Conceding: Streak(m => m.GoalsAgainst > 0));
        var form = current ?? new TeamForm(team, null, null, null, null, null);

        return form with { VenueForm = venue.Length > 0 ? venue : null, Streaks = streaks };
    }

    /// <summary>
    /// Takımın öne çıkan oyuncuları: ilk 11'de en çok başlayan MaxRegulars oyuncu, en çok gol + asist yapan MaxScorers oyuncu ve alan liderleri.
    /// Alan liderleri (en golcü, en çok asist, top kapma, top kesme, çalım) Roles'ta işaretlenir; değeri 0 olan alanda lider yoktur.
    /// Aynı oyuncu birden çok listede varsa bir kez yazılır.
    /// </summary>
    /// <param name="stats">Takımın oyuncularının sezon istatistiği.</param>
    /// <returns>Öne çıkan oyuncular; istatistik yoksa null.</returns>
    public static IReadOnlyList<KeyPlayer>? KeyPlayers(IReadOnlyList<PlayerSeasonStats> stats)
    {
        if (stats.Count == 0)
            return null;

        var teamMatches = stats.Max(s => s.Appearances);
        var leaders = new Dictionary<int, List<string>>();
        void Lead(string role, Func<PlayerSeasonStats, int> value)
        {
            var top = stats.OrderByDescending(value).ThenByDescending(s => s.Minutes).First();
            if (value(top) > 0)
                (leaders.TryGetValue(top.PlayerId, out var roles) ? roles : leaders[top.PlayerId] = []).Add(role);
        }
        Lead(KeyPlayerRoles.TopScorer, s => s.Goals);
        Lead(KeyPlayerRoles.TopAssister, s => s.Assists);
        Lead(KeyPlayerRoles.TopTackler, s => s.Tackles);
        Lead(KeyPlayerRoles.TopInterceptor, s => s.Interceptions);
        Lead(KeyPlayerRoles.TopDribbler, s => s.Dribbles);

        var regulars = stats.Where(s => s.Starts > 0).OrderByDescending(s => s.Starts).ThenByDescending(s => s.Minutes).Take(MaxRegulars);
        var scorers = stats.Where(s => s.Goals + s.Assists > 0).OrderByDescending(s => s.Goals + s.Assists).ThenByDescending(s => s.Goals).Take(MaxScorers);
        var leading = stats.Where(s => leaders.ContainsKey(s.PlayerId));

        return regulars.Concat(scorers).Concat(leading).DistinctBy(s => s.PlayerId)
            .Select(s => new KeyPlayer(s.PlayerId, s.Name, s.Starts, teamMatches, s.Goals, s.Assists, s.Rating,
                leaders.TryGetValue(s.PlayerId, out var roles) ? roles : null))
            .ToList();
    }

    private const int MaxRegulars = 11;

    // Düzenli oyuncu: takımın maçlarının en az yarısında (ve en az 3 maçta) ilk 11'de başlamış. Rotasyon en az bu kadar düzenli oyuncuyla ölçülür.
    private const double RegularShare = 0.5;
    private const int MinRegularStarts = 3;
    private const int MinRegulars = 6;

    /// <summary>
    /// Takımın bu maçtan sonraki ilk resmi maçı (aynı maç ve öncesi sayılmaz).
    /// </summary>
    /// <param name="next">Takımın sonraki maçları (API-Football, en yakın önce).</param>
    /// <param name="match">Bu maç.</param>
    /// <returns>Sonraki maç; yoksa null.</returns>
    public static TeamNextMatch? NextMatch(IReadOnlyList<TeamNextMatch> next, MatchSummary match) =>
        next.Where(m => m.FixtureId != match.Id && m.Kickoff > match.Kickoff + SameMatch).OrderBy(m => m.Kickoff).FirstOrDefault();

    /// <summary>
    /// Resmi ilk 11'de olmayan düzenli oyuncular (rotasyon): sakat / cezalı listesinde olmayanlar dinlendirilmiş sayılır.
    /// </summary>
    /// <remarks>
    /// Düzenli oyuncu: takımın maçlarının en az yarısında ve en az 3 maçta ilk 11'de başlayan, en çok başlayan 11 oyuncu (KeyPlayers).
    /// Eşleştirme oyuncu numarasıyla; 11'de numarası bilinen oyuncu 9'dan azsa ya da düzenli oyuncu 6'dan azsa ölçülmez.
    /// </remarks>
    /// <param name="form">Takımın form satırı (KeyPlayers).</param>
    /// <param name="lineup">Takımın bu maçtaki ilk 11'i.</param>
    /// <param name="absences">Takımın eksik oyuncuları (sakat, cezalı, kadroda yok).</param>
    /// <param name="kind">Yalnızca bu türdeki 11 kullanılır (TeamLineup sabitleri).</param>
    /// <returns>Dinlendirilen oyuncuların adları (en çok başlayan önce); ölçülemiyorsa null, rotasyon yoksa boş liste.</returns>
    public static IReadOnlyList<string>? RestedRegulars(TeamForm? form, TeamLineup? lineup, IEnumerable<TeamAbsence> absences,
        string kind = TeamLineup.Official)
    {
        if (form?.KeyPlayers is not { Count: > 0 } players || lineup is null || lineup.Kind != kind)
            return null;

        var inXi = lineup.Players.Select(p => p.PlayerId).OfType<int>().ToHashSet();
        if (inXi.Count < 9)
            return null;

        var regulars = players
            .Where(p => p.Starts >= Math.Max(MinRegularStarts, p.TeamMatches * RegularShare))
            .OrderByDescending(p => p.Starts)
            .Take(MaxRegulars)
            .ToList();
        if (regulars.Count < MinRegulars)
            return null;

        var absent = absences.Select(a => a.PlayerId).OfType<int>().ToHashSet();
        var absentNames = absences.Select(a => a.Player).ToHashSet(StringComparer.OrdinalIgnoreCase);

        return regulars
            .Where(p => !inXi.Contains(p.PlayerId) && !absent.Contains(p.PlayerId) && !absentNames.Contains(p.Name))
            .Select(p => p.Name)
            .ToList();
    }
    private const int MaxScorers = 3;

    // Deplasman şehri takımın şehrine en fazla bu kadar uzaksa otobüs, daha uzaksa uçak simgesi gösterilir.
    public const double BusDistanceKm = 300;

    /// <summary>
    /// Son maçlar tablosundaki her maça yolculuk türü ekler: iç saha, otobüs (aynı ya da yakın şehir) veya uçak.
    /// Takımın şehri iç saha maçlarında en sık görülen stat şehridir; bilinmiyorsa yedek şehir (bu maçın stadı) kullanılır.
    /// </summary>
    /// <param name="form">Takımın son 5 maçı.</param>
    /// <param name="all">Takımın oynanmış tüm maçları (şehir tespiti için).</param>
    /// <param name="fallbackCity">Takımın şehri iç saha maçlarından bulunamazsa kullanılacak şehir; yoksa null.</param>
    /// <param name="distanceKm">İki şehir arası mesafe (km); bulunamazsa null.</param>
    /// <returns>Travel alanı doldurulmuş form.</returns>
    public static async Task<TeamRecentForm> WithTravelAsync(TeamRecentForm form, IReadOnlyList<TeamRecentMatch> all, string? fallbackCity,
        Func<string, string, Task<double?>> distanceKm)
    {
        var homeCity = HomeCity(all) ?? fallbackCity;

        var matches = new List<TeamRecentMatch>();
        foreach (var m in form.Last)
        {
            string? travel = null;
            if (m.IsHome == true)
                travel = TeamRecentMatch.Home;
            else if (m.IsHome == false && homeCity is not null && m.VenueCity is { } city)
                travel = string.Equals(city, homeCity, StringComparison.OrdinalIgnoreCase) ? TeamRecentMatch.Bus
                    : await distanceKm(homeCity, city) is { } km ? (km <= BusDistanceKm ? TeamRecentMatch.Bus : TeamRecentMatch.Plane)
                    : null;

            matches.Add(m with { Travel = travel });
        }

        return form with { Last = matches };
    }

    /// <summary>
    /// Takımın şehri: iç saha maçlarında en sık görülen stat şehri.
    /// </summary>
    /// <param name="matches">Takımın oynanmış maçları.</param>
    /// <returns>Şehir; bilinmiyorsa null.</returns>
    public static string? HomeCity(IReadOnlyList<TeamRecentMatch> matches) =>
        matches.Where(m => m.IsHome == true && !string.IsNullOrWhiteSpace(m.VenueCity))
            .GroupBy(m => m.VenueCity!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();

    /// <summary>
    /// Takımın kendi liginde oynadığı son maç; ligi ve sezonu bundan anlaşılır (kupa ve Avrupa maçında).
    /// </summary>
    /// <param name="matches">Takımın oynanmış maçları.</param>
    /// <param name="kickoff">Yalnızca bu andan önceki maçlar sayılır.</param>
    /// <returns>Son lig maçı (lig numarası ve sezonu dolu); yoksa null.</returns>
    public static TeamRecentMatch? LastLeagueMatch(IReadOnlyList<TeamRecentMatch> matches, DateTimeOffset kickoff) =>
        matches.Where(m => m is { IsLeague: true, LeagueId: not null, Season: not null } && m.Kickoff < kickoff)
            .OrderByDescending(m => m.Kickoff).FirstOrDefault();

    // Türkiye liglerinin API-Football numaraları (Süper Lig, 1. Lig, 2. Lig, 3. Lig).
    private static readonly HashSet<int> TurkishLeagues = [203, 204, 205, 552, 553, 554, 1027];

    /// <summary>
    /// Takım Türkiye liglerinde mi oynuyor.
    /// </summary>
    /// <param name="matches">Takımın oynanmış maçları.</param>
    /// <param name="kickoff">Yalnızca bu andan önceki maçlar sayılır.</param>
    /// <returns>Son lig maçı bir Türkiye ligindeyse true.</returns>
    public static bool PlaysInTurkey(IReadOnlyList<TeamRecentMatch> matches, DateTimeOffset kickoff) =>
        LastLeagueMatch(matches, kickoff)?.LeagueId is { } league && TurkishLeagues.Contains(league);

    // İki ayaklı eşleşmede ilk maç en fazla bu kadar önce oynanmış sayılır (eleme turları genelde 1-3 hafta arayla).
    private static readonly TimeSpan FirstLegWindow = TimeSpan.FromDays(60);

    /// <summary>
    /// Eleme turunda iki takımın aynı turnuvadaki önceki karşılaşmasını (iki ayaklı eşleşmenin ilk maçı) bulur.
    /// Lig / grup / lig aşaması maçlarında ya da tur bilinmiyorsa aranmaz.
    /// </summary>
    /// <param name="match">Bu maç (tur ve rakip için).</param>
    /// <param name="homeRecent">Ev sahibinin oynanmış maçları (API-Football).</param>
    /// <returns>Ev sahibinin gözünden ilk maç; bulunamazsa null.</returns>
    public static TeamRecentMatch? FirstLeg(MatchSummary match, IReadOnlyList<TeamRecentMatch> homeRecent)
    {
        if (!IsKnockout(match.Round))
            return null;

        return homeRecent
            .Where(m => m.Kickoff < match.Kickoff - SameMatch && m.Kickoff > match.Kickoff - FirstLegWindow
                        && string.Equals(m.Opponent, match.AwayTeam, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(m.Competition, match.League, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.Kickoff)
            .FirstOrDefault();
    }

    /// <summary>
    /// Tur adı eleme turu mu ("Round of 16", "Quarter-finals", "Play-offs"…) ?
    /// Lig ("Regular Season"), grup ve lig aşaması ("League Stage") eleme sayılmaz.
    /// </summary>
    /// <param name="round">API-Football league.round.</param>
    /// <returns>Eleme turuysa true; tur bilinmiyorsa false.</returns>
    public static bool IsKnockout(string? round) =>
        round is { Length: > 0 } r
        && !r.Contains("Regular Season", StringComparison.OrdinalIgnoreCase)
        && !r.Contains("League Stage", StringComparison.OrdinalIgnoreCase)
        && !r.Contains("Group", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// "Son 5 maç" tablosundaki maç öncesi son maçlar: bu maçtan önce oynananlar, en yeni önce.
    /// Bitmiş maç açılsa da maçın kendisi listeye girmez (maç öncesi tablo).
    /// </summary>
    /// <param name="team">Takımın fikstürdeki adı.</param>
    /// <param name="recent">Takımın oynanmış maçları (API-Football).</param>
    /// <param name="kickoff">Bu maçın başlama zamanı.</param>
    /// <returns>Bu maçtan önceki son 5 maç.</returns>
    public static TeamRecentForm Before(string team, IReadOnlyList<TeamRecentMatch> recent, DateTimeOffset kickoff) =>
        new(team, recent.Where(m => m.Kickoff < kickoff - SameMatch).OrderByDescending(m => m.Kickoff).Take(5).ToList());
}
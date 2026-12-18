using System.Reflection;
using System.Text.Json;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Referees;

/*
 * Takım gücü (güçlü / orta / zayıf), hakem istatistiğindeki maç türü için. Kaynak: Data/team-strength.json (gömülü kaynak).
 * - Ulusal yarışma (ülke "World" değil): o ülkenin güçlü takımlar listesi (strongTeams) ve puan durumunda Şampiyonlar Ligi sırasında olan takım (açıklamasında "Champions League") güçlü. Diğerleri puan durumuna göre: küme düşme hattında ya da hattın en çok WeakMargin puan üstünde ise zayıf, değilse orta. Bölge açıklamasında "Relegation" yoksa (ör. küme düşmeyen lig) ya da puan durumu yoksa (kupa) listede olmayanlar orta sayılır.
 * - Uluslararası yarışma ("World"): UEFA kulüp katsayısı sırası (uefaClubRanking) ya da FIFA sırası (fifaRanking); ilk StrongRank güçlü, AverageRank'e kadar orta, sonrası zayıf. Kulüp yarışmasında listede olmayan kulüp zayıf (ilk 150'de değil); milli takım listede yoksa bilinmez (yalnızca "tümü"nde sayılır).
 * - Avrupa kupasında popüler ligden kulüp (PopularLeagues'teki bir ülke ligi: UEFA listesindeki ülke kodu ya da squad-values.json'daki lig kadroları) maça göre yükseltilir (AdjustPair): popüler olmayan zayıf takıma karşı güçlü (güçlü – zayıf); iki popüler kulüp de zayıf görünüyorsa ikisi de güçlü (büyük maç).
 * - Aynı seviyedeki iki takımdan "üstteki" puan durumu ya da sıralama sırası küçük olandır (Order).
 * - Adlar SquadValues.Normalize ile karşılaştırılır (FC / SK gibi ekler, aksan ve büyük harf önemsiz). Dosyadaki ad tek kelimeyse tam eşleşme gerekir ("Inter" ≠ "Inter Turku"); birden çok kelimeyse API adının bu kelimelerin hepsini içermesi yeter ("AZ Alkmaar" ~ "AZ Alkmaar 1967"). API'de farklı yazılan adlar dosyada aliases ile verilir ("Man City").
 * - Dosya elle güncellenir (sıralamalar sezonda bir kez yeterli); değişiklik yeniden derleme / dağıtımla gelir.
 */
public static class TeamStrength
{
    public const int StrongRank = 20;
    public const int AverageRank = 150;
    public const int WeakMargin = 2;
    public const string International = "World";

    private const string ResourceName = "MatchForecast.Api.Data.team-strength.json";
    private static readonly string[] ClubCompetitionWords = ["champions league", "europa", "conference", "super cup", "club world cup"];

    // Ligleri PopularLeagues'te olan UEFA ülkeleri (UEFA sıralamasındaki ülke kodları).
    private static readonly HashSet<string> PopularAssociations = ["TUR", "ENG", "ESP", "ITA", "GER", "FRA", "NED", "POR", "BEL", "SCO"];

    public enum Tier
    {
        Strong,
        Average,
        Weak
    }

    /// <summary>
    /// Takımın seviyesi ve aynı seviyedeki sırası (küçük olan daha üstte).
    /// </summary>
    /// <param name="Level">Güçlü, orta ya da zayıf.</param>
    /// <param name="Order">Puan durumu sırası ya da sıralamadaki yeri; bilinmiyorsa int.MaxValue.</param>
    /// <param name="Popular">Avrupa kupasında popüler bir ligin kulübü mü (AdjustPair).</param>
    public sealed record TeamTier(Tier Level, int Order, bool Popular = false);

    private sealed record StrongList(string Country, string[] Teams);
    private sealed record RankedEntry(int Rank, string Name, string? Country, string[]? Aliases);
    private sealed record Ranking(string? Source, RankedEntry[]? Clubs, RankedEntry[]? Teams);
    private sealed record FileRoot(StrongList[]? StrongTeams, Ranking? UefaClubRanking, Ranking? FifaRanking);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly Lazy<FileRoot> Data = new(Load);

    /// <summary>
    /// Bir yarışma için takım sınıflandırıcısı.
    /// </summary>
    /// <param name="match">Maç (ülke ve lig adı yarışma türü için).</param>
    /// <param name="standings">Yarışmanın puan durumu; yoksa null.</param>
    /// <returns>Takım numarası ve adından seviye; bilinmiyorsa null döndüren işlev.</returns>
    public static Func<int?, string, TeamTier?> Classifier(MatchSummary match, LeagueStandings? standings)
    {
        if (match.Country == International)
        {
            var club = ClubCompetitionWords.Any(w => match.League.Contains(w, StringComparison.OrdinalIgnoreCase));

            return (_, name) => club ? ClubTier(name) : NationTier(name);
        }

        var strong = (Data.Value.StrongTeams ?? [])
            .Where(s => string.Equals(s.Country, match.Country, StringComparison.OrdinalIgnoreCase))
            .SelectMany(s => s.Teams)
            .ToList();
        var rows = standings?.Rows ?? [];
        var zone = rows.Where(r => r.Description?.Contains("Relegation", StringComparison.OrdinalIgnoreCase) == true).ToList();
        int? line = zone.Count > 0 ? zone.Max(r => r.Points) : null;

        return (id, name) =>
        {
            var row = rows.FirstOrDefault(r => id is not null && r.TeamId == id) ?? rows.FirstOrDefault(r => SquadValues.Normalize(r.Team) == SquadValues.Normalize(name));
            var order = row?.Rank ?? int.MaxValue;
            if (strong.Any(s => SameTeam(s, name) || (row is not null && SameTeam(s, row.Team))))
                return new TeamTier(Tier.Strong, order);

            // Listede olmasa da bu sezon Şampiyonlar Ligi sırasında (puan durumu açıklaması "Champions League…") olan takım güçlü sayılır.
            if (row?.Description?.Contains("Champions League", StringComparison.OrdinalIgnoreCase) == true)
                return new TeamTier(Tier.Strong, order);

            if (rows.Count > 0 && row is null)
                return null;

            if (row is not null && line is { } l && row.Points <= l + WeakMargin)
                return new TeamTier(Tier.Weak, order);

            return new TeamTier(Tier.Average, order);
        };
    }

    /// <summary>
    /// Kulübün UEFA katsayı sırasına göre seviyesi; ilk 150'de olmayan kulüp zayıf.
    /// </summary>
    /// <remarks>
    /// Popular: UEFA listesindeki ülkesi popüler lig ülkesi ya da kulüp squad-values.json'daki büyük liglerden birinde.
    /// </remarks>
    /// <param name="name">Kulüp adı (API-Football).</param>
    /// <returns>Seviye.</returns>
    public static TeamTier ClubTier(string name)
    {
        var entry = FindEntry(Data.Value.UefaClubRanking?.Clubs, name);
        var popular = (entry?.Country is { } code && PopularAssociations.Contains(code)) || SquadValues.Find(name) is not null;
        var tier = RankTier(entry?.Rank) ?? new TeamTier(Tier.Weak, int.MaxValue);

        return tier with { Popular = popular };
    }

    /// <summary>
    /// Avrupa kupasında iki kulübün seviyesini maça göre düzeltir.
    /// </summary>
    /// <remarks>
    /// Popüler ligden kulüp, popüler olmayan zayıf kulübe karşı güçlü sayılır (güçlü – zayıf).
    /// İki popüler kulüp de zayıf görünüyorsa ikisi de güçlü sayılır (büyük maç).
    /// Popüler bilgisi olmayan (ulusal lig, milli takım) seviyeler değişmez.
    /// </remarks>
    /// <param name="home">Ev sahibinin seviyesi.</param>
    /// <param name="away">Deplasman takımının seviyesi.</param>
    /// <returns>Düzeltilmiş seviyeler.</returns>
    public static (TeamTier? Home, TeamTier? Away) AdjustPair(TeamTier? home, TeamTier? away)
    {
        if (home is null || away is null)
            return (home, away);

        if (home.Popular && away.Popular && home.Level == Tier.Weak && away.Level == Tier.Weak)
            return (home with { Level = Tier.Strong }, away with { Level = Tier.Strong });

        if (home.Popular && !away.Popular && away.Level == Tier.Weak)
            return (home with { Level = Tier.Strong }, away);

        if (away.Popular && !home.Popular && home.Level == Tier.Weak)
            return (home, away with { Level = Tier.Strong });

        return (home, away);
    }

    /// <summary>
    /// Milli takımın FIFA sırasına göre seviyesi.
    /// </summary>
    /// <param name="name">Ülke adı (API-Football).</param>
    /// <returns>Seviye; sıralama listesinde yoksa null.</returns>
    public static TeamTier? NationTier(string name) => RankTier(FindEntry(Data.Value.FifaRanking?.Teams, name)?.Rank);

    /// <summary>
    /// Dosyadaki ad API'deki takım adıyla eşleşiyor mu.
    /// </summary>
    /// <remarks>
    /// Tek kelimelik dosya adı tam eşleşmeli; çok kelimelide API adının o kelimelerin hepsini içermesi yeter.
    /// </remarks>
    /// <param name="listed">Dosyadaki ad ("AZ Alkmaar", "Inter").</param>
    /// <param name="name">API-Football'daki ad.</param>
    /// <returns>Aynı takım görünüyorsa true.</returns>
    public static bool SameTeam(string listed, string name)
    {
        var (x, y) = (Words(listed), Words(name));
        if (x.Count == 0 || y.Count == 0)
            return false;

        return x.Count == 1 ? x.SetEquals(y) : x.IsSubsetOf(y);
    }

    private static TeamTier? RankTier(int? rank) => rank switch
    {
        null => null,
        <= StrongRank => new TeamTier(Tier.Strong, rank.Value),
        <= AverageRank => new TeamTier(Tier.Average, rank.Value),
        _ => new TeamTier(Tier.Weak, rank.Value)
    };

    private static RankedEntry? FindEntry(RankedEntry[]? entries, string name) =>
        (entries ?? []).FirstOrDefault(e => (e.Aliases ?? []).Prepend(e.Name).Any(n => SameTeam(n, name)));

    private static HashSet<string> Words(string name) =>
        SquadValues.Normalize(name.Replace('ø', 'o').Replace('Ø', 'O').Replace('ð', 'd').Replace('đ', 'd'))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet();

    private static FileRoot Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException($"Embedded resource {ResourceName} not found.");

        return JsonSerializer.Deserialize<FileRoot>(stream, JsonOptions)
               ?? throw new InvalidOperationException("team-strength.json is empty.");
    }
}
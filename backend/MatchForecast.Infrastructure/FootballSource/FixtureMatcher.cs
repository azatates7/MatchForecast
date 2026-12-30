using System.Globalization;
using System.Text;

namespace MatchForecast.Infrastructure.FootballSource;

/// <summary>
/// Eşleştirmede kullanılan maç bilgisi; iki kaynak için ortak.
/// </summary>
/// <param name="Id">Kaynaktaki maç numarası.</param>
/// <param name="Kickoff">Başlama zamanı.</param>
/// <param name="HomeId">Ev sahibinin kaynaktaki numarası; bilinmiyorsa null.</param>
/// <param name="Home">Ev sahibi.</param>
/// <param name="AwayId">Deplasman takımının kaynaktaki numarası; bilinmiyorsa null.</param>
/// <param name="Away">Deplasman takımı.</param>
/// <param name="LeagueId">Ligin kaynaktaki numarası; bilinmiyorsa null.</param>
/// <param name="League">Lig adı.</param>
/// <param name="Country">Ligin ülkesi.</param>
public sealed record SourceFixture(int Id, DateTimeOffset Kickoff, int? HomeId, string Home, int? AwayId, string Away, int? LeagueId = null,
    string? League = null, string? Country = null);

/*
 * İki kaynağın maçlarını eşler: başlama saati yakın olmalı ve iki takımın adı da benzemeli. Tek takımın tutması yetmez.
 * Emin olunamayan maç eşlenmez: yanlış eşleme başka maçın tahminini gösterir, eşlenmeyen maç yalnızca ayrı numara alır.
 */
public static class FixtureMatcher
{
    private static readonly TimeSpan SameKickoff = TimeSpan.FromMinutes(20);
    // Saati değişen maç: iki takım da kesin aynıysa bu kadar farka izin verilir.
    private static readonly TimeSpan MovedKickoff = TimeSpan.FromHours(14);
    private const double MinTeam = 0.45;
    private const double MinTotal = 1.4;
    private const double CertainTotal = 1.9;
    private const double MinMargin = 0.2;

    // Kulüp adında ayırt edici olmayan ekler.
    private static readonly HashSet<string> Noise =
        ["fc", "cf", "sc", "ac", "afc", "sk", "fk", "bk", "if", "ff", "jk", "kv", "sv", "tsv", "vfb", "vfl", "ssc", "as", "us", "ss", "cd", "ud", "rc", "rcd", "club", "de", "the", "calcio", "spor", "kulubu", "futbol", "football"];

    // Aynı kulübün başka takımı: iki tarafta aynı olmalı.
    private static readonly HashSet<string> Squads = ["w", "women", "kadin", "ii", "iii", "b", "u17", "u18", "u19", "u20", "u21", "u23", "reserves", "youth"];

    /// <summary>
    /// İki kaynağın maçlarını birebir eşler.
    /// </summary>
    /// <param name="left">Eşlenecek maçlar (Bzzoiro).</param>
    /// <param name="right">Aday maçlar (API-Football).</param>
    /// <param name="knownTeam">Sol takım numarasının bilinen sağ karşılığı; bilinmiyorsa null.</param>
    /// <returns>Eşleşen çiftler; her maç en çok bir kez geçer.</returns>
    public static List<(SourceFixture Left, SourceFixture Right)> Match(IReadOnlyCollection<SourceFixture> left, IReadOnlyCollection<SourceFixture> right,
        Func<int, int?>? knownTeam = null)
    {
        var scored = new List<(SourceFixture Left, SourceFixture Right, double Score)>();
        foreach (var l in left)
            foreach (var r in right)
            {
                var gap = (l.Kickoff - r.Kickoff).Duration();
                if (gap > MovedKickoff)
                    continue;

                var (home, away) = (Team(l.HomeId, l.Home, r.HomeId, r.Home, knownTeam), Team(l.AwayId, l.Away, r.AwayId, r.Away, knownTeam));
                var total = home + away;
                if (Math.Min(home, away) >= MinTeam && total >= (gap <= SameKickoff ? MinTotal : CertainTotal))
                    scored.Add((l, r, total));
            }

        var result = new List<(SourceFixture, SourceFixture)>();
        foreach (var best in scored)
        {
            // Aynı maçın başka adayı buna yakın puan aldıysa hangisi olduğu belirsizdir.
            var rival = scored.Where(x => (x.Left.Id == best.Left.Id) != (x.Right.Id == best.Right.Id)).Select(x => x.Score).DefaultIfEmpty(0).Max();
            if (best.Score - rival >= MinMargin)
                result.Add((best.Left, best.Right));
        }

        return result;
    }

    private static double Team(int? leftId, string left, int? rightId, string right, Func<int, int?>? knownTeam)
    {
        if (leftId is { } l && rightId is { } r && knownTeam?.Invoke(l) is { } known)
            return known == r ? 1 : 0;

        return Similarity(left, right);
    }

    /// <summary>
    /// İki takım adının benzerliği.
    /// </summary>
    /// <param name="a">Birinci ad.</param>
    /// <param name="b">İkinci ad.</param>
    /// <returns>0 (farklı) ile 1 (aynı) arası; kadın, altyapı ya da yedek takım işareti farklıysa 0.</returns>
    public static double Similarity(string a, string b)
    {
        var (x, y) = (Words(a), Words(b));
        if (!x.Where(Squads.Contains).ToHashSet().SetEquals(y.Where(Squads.Contains)))
            return 0;

        var (coreX, coreY) = (Core(x), Core(y));
        if (coreX.Count == 0 || coreY.Count == 0)
            return 0;

        if (coreX.ToHashSet().SetEquals(coreY))
            return 1;

        var (small, large) = coreX.Count <= coreY.Count ? (coreX, coreY) : (coreY, coreX);
        // "Galatasaray" / "Galatasaray Istanbul", "Man City" / "Manchester City": kısa adın her kelimesi uzun addaki bir kelimenin başı.
        if (small.All(w => large.Any(v => v.StartsWith(w, StringComparison.Ordinal) || w.Length > 3 && w.StartsWith(v, StringComparison.Ordinal))))
            return 0.85;

        return Dice(string.Concat(coreX), string.Concat(coreY));
    }

    private static List<string> Core(List<string> words)
    {
        var core = words.Where(w => !Noise.Contains(w)).ToList();

        return core.Count > 0 ? core : words;
    }

    private static List<string> Words(string name)
    {
        var text = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || c is '\'' or '’' or '.')
                continue;

            text.Append(char.ToLowerInvariant(c) switch
            {
                'ı' => "i",
                'ø' => "o",
                'ł' => "l",
                'đ' => "d",
                'ß' => "ss",
                'æ' => "ae",
                'œ' => "oe",
                var lower when char.IsLetterOrDigit(lower) => lower.ToString(),
                _ => " "
            });
        }

        return text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    // Ortak harf çiftlerinin oranı.
    private static double Dice(string a, string b)
    {
        if (a.Length < 2 || b.Length < 2)
            return a == b ? 1 : 0;

        var pairs = Enumerable.Range(0, a.Length - 1).Select(i => a.Substring(i, 2)).ToList();
        var total = pairs.Count + b.Length - 1;
        var common = Enumerable.Range(0, b.Length - 1).Count(i => pairs.Remove(b.Substring(i, 2)));

        return 2.0 * common / total;
    }
}

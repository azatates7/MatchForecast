using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Absences;

/*
 * Basında muhtemel 11 bulunamayan takım için yedek muhtemel 11: takımın son maçlarının resmi 11'lerinden.
 * - Esas: en son maçın 11'i (diziliş ve sıra korunur).
 * - Bu maçta kesin eksik (cezalı, sakat, kadroda yok) olan oyuncunun yerine, önceki maçların 11'lerinde aynı mevkide en çok başlamış (eşitlikte daha yeni maçtaki) ve eksik olmayan oyuncu konur.
 * - Yerine aynı mevkiden kimse bulunamazsa 11 oluşturulmaz (eksik / yanlış 11 göstermektense hiç göstermemek).
 * Şüpheli (Doubtful) oyuncu 11'de kalır: oynama ihtimali var.
 * Muhtemel yedekler (Bench): önce son maçın kadrosundakiler, sonra son maçların maç kadrolarında (ilk 11 + yedek) en çok yer alan, muhtemel 11'de olmayan ve kesin eksik olmayan oyuncular; sayı son maçlardaki en büyük yedek sayısı kadardır (en fazla 12).
 */
public static class RecentLineups
{
    /// <summary>
    /// Son maçların resmi 11'lerinden muhtemel 11 oluşturur (kurallar dosya başında).
    /// </summary>
    /// <param name="team">Fikstürdeki takım adı (sonuçtaki Team).</param>
    /// <param name="recent">Takımın son maçlarındaki resmi 11'leri, en yeni önce.</param>
    /// <param name="ruledOut">Takımın bu maçta kesin oynamayacak oyuncuları.</param>
    /// <returns>Muhtemel 11 (Kind = Probable); oluşturulamazsa null.</returns>
    public static TeamLineup? Build(string team, IReadOnlyList<TeamLineup> recent, IReadOnlyList<TeamAbsence> ruledOut)
    {
        if (recent.Count == 0 || recent[0].Players.Count != 11)
            return null;

        bool Out(LineupPlayer p) => ruledOut.Any(a => Same(a, p));
        var players = recent[0].Players.ToList();
        for (var i = 0; i < players.Count; i++)
        {
            if (!Out(players[i]))
                continue;

            var position = players[i].Position;
            var replacement = recent.Skip(1)
                .SelectMany(l => l.Players)
                .Where(p => position is not null && p.Position == position && !Out(p) && !players.Any(x => Key(x) == Key(p)))
                .GroupBy(Key)
                .OrderByDescending(g => g.Count())
                .Select(g => g.First())
                .FirstOrDefault();
            if (replacement is null)
                return null;

            players[i] = replacement;
        }

        return new TeamLineup(team, recent[0].Formation, players, TeamLineup.Probable);
    }

    /// <summary>
    /// En fazla bu kadar muhtemel yedek yazılır (Süper Lig'de maç kadrosunda 12 yedek olabilir).
    /// </summary>
    public const int MaxBench = 12;

    /// <summary>
    /// Son maçların maç kadrolarından muhtemel yedekler (kurallar dosya başında).
    /// </summary>
    /// <param name="xi">Bu maçın muhtemel 11'i.</param>
    /// <param name="recent">Takımın son maçlarındaki resmi kadroları (ilk 11 + yedekler), en yeni önce.</param>
    /// <param name="ruledOut">Takımın bu maçta kesin oynamayacak oyuncuları.</param>
    /// <returns>Muhtemel yedekler (en sık kadroda olan önce); son maçlarda yedek bilgisi yoksa boş liste.</returns>
    public static IReadOnlyList<LineupPlayer> Bench(TeamLineup xi, IReadOnlyList<TeamLineup> recent, IReadOnlyList<TeamAbsence> ruledOut)
    {
        var size = Math.Min(MaxBench, recent.Select(l => l.Substitutes?.Count ?? 0).DefaultIfEmpty(0).Max());
        if (size == 0)
            return [];

        bool InXi(LineupPlayer p) => xi.Players.Any(x => (x.PlayerId is { } a && p.PlayerId is { } b)
            ? a == b
            : SquadMatcher.Find(x.Name, null, [new SquadPlayer(0, p.Name, null, null, null)]) is not null);

        return recent
            .SelectMany((l, i) => l.Players.Concat(l.Substitutes ?? []).Select(p => (Player: p, Order: i)))
            .Where(x => !InXi(x.Player) && !ruledOut.Any(a => Same(a, x.Player)))
            .GroupBy(x => Key(x.Player))
            // En son maçın kadrosundaki oyuncular önce (kısa süre önce oyuna girenler de dahil); eski maçlarda sık görünen ama son maçta kadroda olmayanlar sonra.
            .OrderBy(g => g.Any(x => x.Order == 0) ? 0 : 1)
            .ThenByDescending(g => g.Count())
            .ThenBy(g => g.Min(x => x.Order))
            .Take(size)
            .Select(g => g.OrderBy(x => x.Order).First().Player)
            .ToList();
    }

    /// <summary>
    /// Muhtemel 11'de bu maçta kesin oynamayacak (cezalı, sakat, kadroda yok) bir oyuncu var mı; resmi 11'e bakılmaz.
    /// </summary>
    /// <param name="lineup">Takımın 11'i.</param>
    /// <param name="absences">Maçın eksik oyuncuları (iki takım).</param>
    /// <returns>Muhtemel 11'de kesin eksik varsa true.</returns>
    public static bool IncludesRuledOut(TeamLineup lineup, IReadOnlyList<TeamAbsence> absences) =>
        lineup.Kind == TeamLineup.Probable
        && absences.Any(a => a.Team == lineup.Team && a.Status != TeamAbsence.Doubtful && lineup.Players.Any(p => Same(a, p)));

    private static string Key(LineupPlayer p) => p.PlayerId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? p.Name;

    // Eksik oyuncu ile 11'deki oyuncu aynı kişi mi: kadro numarasıyla, yoksa adla (SquadMatcher kuralları).
    private static bool Same(TeamAbsence a, LineupPlayer p)
    {
        if (a.PlayerId is { } aid && p.PlayerId is { } pid)
            return aid == pid;

        return SquadMatcher.Find(a.Player, null, [new SquadPlayer(0, p.Name, null, null, null)]) is not null;
    }
}
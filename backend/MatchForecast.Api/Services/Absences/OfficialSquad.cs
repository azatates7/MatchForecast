using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Absences;

/*
 * Eksik oyuncu listesini açıklanan resmi maç kadrosuyla (ilk 11 + yedekler) uzlaştırır; araştırma saatler önce yapılmış olabilir, resmi kadro kesindir.
 * - Resmi kadroda olan oyuncu eksik listesinden çıkar (aynı oyuncu hem "Sakat" hem ilk 11'de görünmesin).
 * - Şüpheli oyuncu kadroda yoksa "NotInSquad" olur: durumu netleşmiştir. Yedekler bilinmiyorsa şüpheli olduğu gibi kalır.
 * - Eşleştirme önce oyuncu numarasıyla; iki tarafın da numarası biliniyorsa yalnızca onunla (aynı soyadlı başka oyuncu karışmasın), değilse adla (SquadMatcher).
 * - Resmi 11'i olmayan takımın eksikleri değişmez.
 */
public static class OfficialSquad
{
    public static AbsenceReport? Reconcile(AbsenceReport? report, IReadOnlyList<TeamLineup>? lineups)
    {
        if (report is not { Players.Count: > 0 } || lineups is not { Count: > 0 })
            return report;

        var players = new List<TeamAbsence>();
        foreach (var absence in report.Players)
        {
            var official = lineups.FirstOrDefault(l => l.Team == absence.Team && l.Kind == TeamLineup.Official && l.Players.Count > 0);
            if (official is null)
            {
                players.Add(absence);
                continue;
            }

            if (InSquad(absence, official))
                continue;

            players.Add(absence.Status == TeamAbsence.Doubtful && official.Substitutes is { Count: > 0 }
                ? absence with { Status = TeamAbsence.NotInSquad, Reason = new LocalizedText("Maç kadrosuna alınmadı", "Left out of the matchday squad") }
                : absence);
        }

        return report with { Players = players };
    }

    private static bool InSquad(TeamAbsence absence, TeamLineup official)
    {
        var squad = official.Players.Concat(official.Substitutes ?? []).ToList();
        if (absence.PlayerId is { } id && squad.Any(p => p.PlayerId == id))
            return true;

        // Numarası bilinen eksik, numarası bilinen başka bir oyuncuyla adından eşleştirilmez.
        var candidates = squad
            .Where(p => absence.PlayerId is null || p.PlayerId is null)
            .Select((p, i) => new SquadPlayer(p.PlayerId ?? -1 - i, p.Name, p.Position, p.Number, p.Photo))
            .ToList();

        return SquadMatcher.Find(absence.Player, null, candidates) is { } match && SameInitial(absence.Player, match.Name);
    }

    // Tek adaylı soyadı eşleşmesinde adın baş harfi de tutmalı ("A. Yılmaz" sakat, "B. Yılmaz" ilk 11'de); tek adla yazılan oyuncuda baş harf aranmaz.
    private static bool SameInitial(string a, string b)
    {
        var (x, y) = (a.Trim(), b.Trim());
        if (!x.Contains(' ') || !y.Contains(' '))
            return true;

        return string.Compare(x[..1], y[..1], System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) == 0;
    }
}

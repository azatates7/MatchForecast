using System.Globalization;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Küçük etkiler: yeni teknik direktör, maç yoğunluğu, seyahat ve penaltıcı. Prompt'a "Ek bilgiler" satırları olarak girer.
 * Hesaba sayı olarak katılmazlar: geçmiş maçlarda etkileri güvenle ölçülemedi, model yalnızca hafifçe dikkate alır.
 * Derbi, tarafsız saha, seyircisiz maç ve aradaki maçlar da burada yazılır; bunların sayısal etkisi GoalBaseline'dadır.
 * Bilgisi olmayan madde yazılmaz.
 */
public static class MatchNotes
{
    public const int NewCoachDays = 45;
    public const int BusyDays = 14;
    // Bu kadar maçtan az oynanmışsa yoğunluk yazılmaz.
    public const int BusyMatches = 4;
    public const double LongTripKm = 300;
    private const int MinPenalties = 2;

    private static readonly TimeSpan SameMatch = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Bir takımın verileri.
    /// </summary>
    /// <param name="Name">Takımın adı.</param>
    /// <param name="Recent">Oynanmış son maçları.</param>
    /// <param name="Players">Oyuncularının sezon istatistiği.</param>
    /// <param name="Coach">Teknik direktör kaydı; yoksa null.</param>
    /// <param name="Penalties">Aramada bulunan penaltılar; oyuncu istatistiğinde yoksa kullanılır.</param>
    public sealed record Side(string Name, IReadOnlyList<TeamRecentMatch> Recent, IReadOnlyList<PlayerSeasonStats> Players, TeamCoachRecord? Coach,
        TeamPenalties? Penalties = null);

    /// <summary>
    /// Maçın ortamı.
    /// </summary>
    /// <param name="Derby">Büyük rekabet (Derbies).</param>
    /// <param name="Neutral">Tarafsız saha (VenueEffect).</param>
    /// <param name="ClosedDoors">Seyircisiz maç.</param>
    /// <param name="Meetings">Aradaki maçlar, ev sahibinin gözünden.</param>
    public sealed record Setting(bool Derby, bool Neutral, bool ClosedDoors, IReadOnlyList<TeamRecentMatch> Meetings);

    /// <summary>
    /// Prompt satırlarını oluşturur.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="home">Ev sahibi.</param>
    /// <param name="away">Deplasman takımı.</param>
    /// <param name="absences">Eksik oyuncular (penaltıcının durumu için).</param>
    /// <param name="awayTripKm">Deplasman takımının yolu (km); bilinmiyorsa null.</param>
    /// <param name="setting">Maçın ortamı (derbi, tarafsız saha, seyircisiz, aradaki maçlar); yoksa null.</param>
    /// <returns>Satırlar; bilgi yoksa boş liste.</returns>
    public static IReadOnlyList<string> Build(MatchSummary match, Side home, Side away, IReadOnlyList<TeamAbsence> absences, double? awayTripKm,
        Setting? setting = null)
    {
        var lines = new List<string>();
        if (setting is { Derby: true })
            lines.Add("Derbi: iki takım arasında büyük rekabet var.");

        if (setting is { Neutral: true })
            lines.Add("Tarafsız saha: ev sahibi avantajı yok.");

        if (setting is { ClosedDoors: true })
            lines.Add("Seyircisiz maç: ev sahibi avantajı azalır.");

        var meetings = HeadToHead.Before(setting?.Meetings ?? [], match).Where(m => m is { GoalsFor: not null, GoalsAgainst: not null }).Take(HeadToHead.Count).ToList();
        if (meetings.Count > 0)
            lines.Add($"Aradaki son {meetings.Count} maç ({home.Name} açısından, en yeni önce): {string.Join(", ", meetings.Select(Meeting))}.");

        void Add(string title, Func<Side, string?> describe)
        {
            var parts = new[] { home, away }.Select(describe).OfType<string>().ToList();
            if (parts.Count > 0)
                lines.Add($"{title}: {string.Join("; ", parts)}.");
        }

        Add("Yeni teknik direktör", s => NewCoach(s, match.Kickoff));
        Add($"Maç yoğunluğu (son {BusyDays} gün)", s => Busy(s, match.Kickoff));
        if (awayTripKm is { } km && km >= LongTripKm)
            lines.Add($"Seyahat: {away.Name} yaklaşık {(Math.Round(km / 50) * 50).ToString("0", CultureInfo.InvariantCulture)} km yol geliyor.");

        Add("Penaltıcı", s => PenaltyTaker(s, absences));

        return lines;
    }

    // "G 2-1 (iç saha, 2026)"
    private static string Meeting(TeamRecentMatch m)
    {
        var letter = m.GoalsFor > m.GoalsAgainst ? "G" : m.GoalsFor == m.GoalsAgainst ? "B" : "M";

        return $"{letter} {m.GoalsFor}-{m.GoalsAgainst} ({(m.IsHome == true ? "iç saha" : "deplasman")}, {m.Kickoff.Year})";
    }

    private static string? NewCoach(Side side, DateTimeOffset kickoff)
    {
        if (side.Coach is not { Current: { } name, CurrentSince: { } since })
            return null;

        var days = DateOnly.FromDateTime(kickoff.ToLocalTime().DateTime).DayNumber - since.DayNumber;

        return days is >= 0 and <= NewCoachDays ? $"{side.Name} {name} ({days} gündür görevde)" : null;
    }

    private static string? Busy(Side side, DateTimeOffset kickoff)
    {
        var count = side.Recent.Count(m => m.Kickoff < kickoff - SameMatch && m.Kickoff >= kickoff.AddDays(-BusyDays));

        return count >= BusyMatches ? $"{side.Name} {count} maç oynadı" : null;
    }

    private static string? PenaltyTaker(Side side, IReadOnlyList<TeamAbsence> absences)
    {
        if (!PenaltyResearch.IsKnown(side.Players))
            return ResearchedTaker(side, absences);

        var taker = side.Players.OrderByDescending(p => p.PenaltiesScored).ThenByDescending(p => p.Minutes).FirstOrDefault();
        if (taker is null || taker.PenaltiesScored is null or < MinPenalties)
            return null;

        var missing = absences.Any(a => a.Team == side.Name && a.Status != TeamAbsence.Doubtful
            && (a.PlayerId == taker.PlayerId || string.Equals(a.Player, taker.Name, StringComparison.OrdinalIgnoreCase)));

        return $"{side.Name} {taker.Name} ({taker.PenaltiesScored} penaltı golü{(missing ? ", bu maçta eksik" : "")})";
    }

    // Aramadaki penaltıcının oyuncu numarası yoktur; eksik listesiyle adı karşılaştırılır.
    private static string? ResearchedTaker(Side side, IReadOnlyList<TeamAbsence> absences)
    {
        if (side.Penalties is not { Taker: { } taker, TakerGoals: >= MinPenalties and var goals })
            return null;

        var missing = absences.Any(a => a.Team == side.Name && a.Status != TeamAbsence.Doubtful && GeminiAbsenceResearcher.SamePerson(a.Player, taker));

        return $"{side.Name} {taker} ({goals} penaltı golü{(missing ? ", bu maçta eksik" : "")})";
    }
}

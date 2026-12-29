using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Push;

/*
 * Maç sürerken giden bildirimlerin metinleri ve "hangi olay yeni" kararı (gol, iptal edilen gol, kırmızı kart, devre arası, maç sonu). Veritabanı ve ağ yok; taramayı FavoriteNotificationWorker yapar.
 * - Etiketler (tag) skoru / kart sayısını içerir: aynı etiketli bildirim eskisinin yerine sessizce geçtiği için her gol ayrı etiket alır.
 * - Golü atan yalnızca olay listesi skorla tutuyorsa yazılır; kaynakta olay skordan geç gelebilir, o zaman dakika ve skor yeter.
 */
public static class LiveMatchNotifications
{
    private static readonly string[] GoalTypes = [MatchEventTypes.Goal, MatchEventTypes.PenaltyGoal, MatchEventTypes.OwnGoal];

    /// <summary>
    /// Kırmızı kartlar (ikinci sarıdan olanlar dahil), oyuncu başına bir kez.
    /// </summary>
    /// <remarks>
    /// Kaynak, ikinci sarıdan atılan oyuncuyu bazen iki ayrı olay olarak verir.
    /// </remarks>
    /// <param name="events">Maçın olayları.</param>
    /// <returns>Kartlar, zaman sırasıyla.</returns>
    public static List<MatchEvent> RedCards(IReadOnlyList<MatchEvent> events) =>
        events.Where(e => e.Type is MatchEventTypes.RedCard or MatchEventTypes.SecondYellow)
            .DistinctBy(e => (e.Side, e.PlayerId?.ToString() ?? e.Player ?? $"{e.Minute}+{e.Extra}"))
            .ToList();

    /// <summary>
    /// Gol bildirimi: "GOL! Kuzeyspor 2-1 Limangücü" / "66' M. Aydın (penaltı)".
    /// </summary>
    /// <param name="live">Maçın güncel hali.</param>
    /// <param name="knownGoals">Daha önce bildirilen toplam gol; sonrakiler yeni sayılır.</param>
    /// <param name="lang">Abonelik dili.</param>
    /// <returns>Bildirim.</returns>
    public static PushMessage Goal(LiveSnapshot live, int knownGoals, string lang)
    {
        var match = live.Match;
        var goals = live.Events.Where(e => GoalTypes.Contains(e.Type)).ToList();
        var total = (match.HomeGoals ?? 0) + (match.AwayGoals ?? 0);
        var added = goals.Count == total ? goals.Skip(knownGoals).ToList() : [];
        var body = added.Count > 0
            ? string.Join(", ", added.Select(e => $"{Minute(e.Minute, e.Extra)} {e.Player ?? Team(match, e.Side)}{Kind(e.Type, lang)}"))
            : Clock(match, lang);

        return new PushMessage($"{PushLanguage.T(lang, "GOL!", "GOAL!", "TOR!")} {Score(match)}", body, Url(match), Tag(match, $"goal-{match.HomeGoals}-{match.AwayGoals}"));
    }

    public static PushMessage GoalCancelled(MatchSummary match, string lang) =>
        new($"{PushLanguage.T(lang, "Gol iptal", "Goal cancelled", "Tor aberkannt")}: {Score(match)}", Clock(match, lang), Url(match),
            Tag(match, $"goal-cancelled-{match.HomeGoals}-{match.AwayGoals}"));

    /// <summary>
    /// Kırmızı kart bildirimi: "Kırmızı kart: Limangücü" / "58' E. Kaya · Kuzeyspor 2-1 Limangücü".
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="card">Kart.</param>
    /// <param name="number">Maçtaki kaçıncı kırmızı kart (etiket için).</param>
    /// <param name="lang">Abonelik dili.</param>
    /// <returns>Bildirim.</returns>
    public static PushMessage RedCard(MatchSummary match, MatchEvent card, int number, string lang)
    {
        var player = card.Player is null ? "" : $" {card.Player}";

        return new PushMessage($"{PushLanguage.T(lang, "Kırmızı kart", "Red card", "Rote Karte")}: {Team(match, card.Side)}",
            $"{Minute(card.Minute, card.Extra)}{player} · {Score(match)}", Url(match), Tag(match, $"red-{number}"));
    }

    public static PushMessage HalfTime(MatchSummary match, string lang) =>
        new($"{PushLanguage.T(lang, "Devre arası", "Half-time", "Halbzeit")}: {Score(match)}",
            PushLanguage.T(lang, "İlk yarı bitti.", "The first half is over.", "Die erste Halbzeit ist vorbei."), Url(match), Tag(match, "halftime"));

    /// <summary>
    /// Maç sonu bildirimi: skor ve maçtan önce üretilmiş tahminin sonucu.
    /// </summary>
    /// <param name="match">Bitmiş maç.</param>
    /// <param name="settlement">Tahmin sonucu; tahmin yoksa ya da sonuç henüz değerlendirilemiyorsa null.</param>
    /// <param name="lang">Abonelik dili.</param>
    /// <returns>Bildirim.</returns>
    public static PushMessage FullTime(MatchSummary match, MatchSettlementResponse? settlement, string lang)
    {
        var parts = new List<string>();
        if (match.Status is "AET")
            parts.Add(PushLanguage.T(lang, "Uzatmada bitti", "After extra time", "Nach Verlängerung"));
        else if (match.Status is "PEN")
            parts.Add(PushLanguage.T(lang, "Penaltılarla bitti", "Decided on penalties", "Entscheidung im Elfmeterschießen"));

        // Maç başladıktan sonra üretilen tahminin tutması bir şey ifade etmez.
        if (settlement is { BeforeKickoff: true })
        {
            if (settlement.FullTime is { Hit: { } hit } outcome)
                parts.Add(hit
                    ? PushLanguage.T(lang, $"Tahmin tuttu: {Outcome(match, outcome.Outcome, lang)}", $"Forecast correct: {Outcome(match, outcome.Outcome, lang)}",
                        $"Prognose richtig: {Outcome(match, outcome.Outcome, lang)}")
                    : PushLanguage.T(lang, $"Tahmin tutmadı: {Outcome(match, outcome.Outcome, lang)}", $"Forecast missed: {Outcome(match, outcome.Outcome, lang)}",
                        $"Prognose falsch: {Outcome(match, outcome.Outcome, lang)}"));

            if (settlement.Settled > 0)
                parts.Add(PushLanguage.T(lang, $"{settlement.Hits}/{settlement.Settled} seçenek tuttu", $"{settlement.Hits}/{settlement.Settled} picks correct",
                    $"{settlement.Hits}/{settlement.Settled} Tipps richtig"));
        }

        var body = parts.Count > 0 ? string.Join(" · ", parts) : PushLanguage.T(lang, "Maç sona erdi.", "The match is over.", "Das Spiel ist beendet.");

        return new PushMessage($"{PushLanguage.T(lang, "Maç bitti", "Full time", "Abpfiff")}: {Score(match)}", body, Url(match), Tag(match, "fulltime"));
    }

    private static string Outcome(MatchSummary match, string outcome, string lang) => outcome switch
    {
        "home" => PushLanguage.T(lang, $"{match.HomeTeam} kazanır", $"{match.HomeTeam} win", $"Sieg {match.HomeTeam}"),
        "away" => PushLanguage.T(lang, $"{match.AwayTeam} kazanır", $"{match.AwayTeam} win", $"Sieg {match.AwayTeam}"),
        _ => PushLanguage.T(lang, "beraberlik", "draw", "Unentschieden")
    };

    private static string Kind(string type, string lang) => type switch
    {
        MatchEventTypes.PenaltyGoal => PushLanguage.T(lang, " (penaltı)", " (pen.)", " (Elfmeter)"),
        MatchEventTypes.OwnGoal => PushLanguage.T(lang, " (kendi kalesine)", " (own goal)", " (Eigentor)"),
        _ => ""
    };

    private static string Clock(MatchSummary match, string lang) =>
        match.Elapsed is { } minute ? Minute(minute, match.ElapsedExtra) : PushLanguage.T(lang, "Maç sürüyor.", "The match is under way.", "Das Spiel läuft.");

    private static string Minute(int minute, int? extra) => extra is > 0 ? $"{minute}+{extra}'" : $"{minute}'";
    private static string Team(MatchSummary match, string side) => side == "home" ? match.HomeTeam : match.AwayTeam;
    private static string Score(MatchSummary match) => $"{match.HomeTeam} {match.HomeGoals}-{match.AwayGoals} {match.AwayTeam}";
    private static string Url(MatchSummary match) => $"/match/{match.Id}";
    private static string Tag(MatchSummary match, string kind) => $"match-{match.Id}-{kind}";
}

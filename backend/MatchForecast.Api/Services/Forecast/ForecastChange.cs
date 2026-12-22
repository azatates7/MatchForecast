using System.Globalization;
using MatchForecast.Api.Services.Push;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Maç öncesi yenilemede (resmi 11'le) tahminin değişip değişmediği: maç sonu favorisi (1 / X / 2) ya da onunla uyumlu en olası skor değiştiyse "değişti" sayılır. Skor seçimi ekrandakiyle aynıdır (frontend periodSummaries): olası skorlardan favori sonuçla uyumlu ilki, yoksa ilki. Değiştiyse favori maçı takip edenlere bildirim gider (PreMatchRefreshJob).
 */
public static class ForecastChange
{
    /// <summary>
    /// Maç sonu tahmini: favori taraf ("home" | "draw" | "away"), olasılığı ve uyumlu en olası skor.
    /// </summary>
    /// <param name="Side">Favori taraf.</param>
    /// <param name="Percent">Favorinin olasılığı (%).</param>
    /// <param name="Score">Uyumlu en olası skor; olası skor yoksa null.</param>
    public sealed record Pick(string Side, int Percent, ScoreChance? Score);

    /// <summary>
    /// Olasılıklardan maç sonu tahmini.
    /// </summary>
    /// <param name="o">Tahminin olasılıkları.</param>
    /// <returns>Favori taraf, olasılığı ve uyumlu skor.</returns>
    public static Pick FullTime(OutcomeProbabilities o)
    {
        var (side, percent) = o.Home >= o.Draw && o.Home >= o.Away ? ("home", o.Home)
            : o.Away > o.Draw ? ("away", o.Away)
            : ("draw", o.Draw);
        bool Fits(ScoreChance s) => side switch
        {
            "home" => s.Home > s.Away,
            "away" => s.Home < s.Away,
            _ => s.Home == s.Away,
        };
        var score = o.LikelyScores?.FirstOrDefault(Fits) ?? (o.LikelyScores is { Count: > 0 } ? o.LikelyScores[0] : null);

        return new Pick(side, percent, score);
    }

    /// <summary>
    /// Maç sonu favorisi ya da uyumlu en olası skor değişti mi.
    /// </summary>
    /// <param name="previous">Yenilemeden önceki tahmin.</param>
    /// <param name="current">Yeni tahminin olasılıkları.</param>
    /// <returns>Değiştiyse true.</returns>
    public static bool Changed(PreviousForecast previous, OutcomeProbabilities current)
    {
        var (before, after) = (FullTime(previous.Outcomes), FullTime(current));

        return before.Side != after.Side || before.Score?.Home != after.Score?.Home || before.Score?.Away != after.Score?.Away;
    }

    /// <summary>
    /// Bildirim: "Galatasaray – Fenerbahçe: resmi 11'lerle tahmin değişti. Galatasaray kazanır 2-1 =&gt; Beraberlik 1-1."
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="previous">Yenilemeden önceki tahmin.</param>
    /// <param name="current">Yeni tahminin olasılıkları.</param>
    /// <param name="lang">Kullanıcının dili ("tr" | "en").</param>
    /// <returns>Bildirim; dokununca maç açılır.</returns>
    public static PushMessage Message(MatchSummary match, PreviousForecast previous, OutcomeProbabilities current, string lang)
    {
        var en = lang.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        var teams = $"{match.HomeTeam} – {match.AwayTeam}";
        var change = $"{Text(match, FullTime(previous.Outcomes), en)} => {Text(match, FullTime(current), en)}";

        return en
            ? new PushMessage("Forecast updated", $"{teams}: forecast changed with the starting XIs. {change}.", $"/#match/{match.Id}", $"match-{match.Id}-forecast")
            : new PushMessage("Tahmin güncellendi", $"{teams}: resmi 11'lerle tahmin değişti. {change}.", $"/#match/{match.Id}", $"match-{match.Id}-forecast");
    }

    // "Galatasaray kazanır 2-1" / "Beraberlik 1-1"
    private static string Text(MatchSummary match, Pick pick, bool en)
    {
        var side = pick.Side switch
        {
            "home" => en ? $"{match.HomeTeam} win" : $"{match.HomeTeam} kazanır",
            "away" => en ? $"{match.AwayTeam} win" : $"{match.AwayTeam} kazanır",
            _ => en ? "Draw" : "Beraberlik",
        };

        return pick.Score is { } s ? $"{side} {s.Home.ToString(CultureInfo.InvariantCulture)}-{s.Away.ToString(CultureInfo.InvariantCulture)}" : side;
    }
}
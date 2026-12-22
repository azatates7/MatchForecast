using System.Globalization;
using System.Text;

namespace MatchForecast.Api.Services.Ask;

/*
 * Soruda adı geçen takımları bulur (AI çağrılmadan).
 * - Aksan ve büyük / küçük harf yok sayılır; Türkçe ekler kesme işaretinden sonra ("Trabzonspor'un") ya da bitişik ("Galatasarayın") olabilir.
 * - Kısaltılmış ad da tutar ("Trabzon" => Trabzonspor); en az 5 harf aranır.
 * - Sorudaki "Trabzonspor" adı "1461 Trabzon FK" sayılmaz: "spor" ek değil, başka kulübün adıdır. Yalnızca "Trabzon" yazılırsa Trabzonspor önce gelir (SporBonus).
 * - Birçok takımda geçen sözcükler (City, United, Real ...) tek başına eşleşme sayılmaz, yalnızca adayları ayırır ("Manchester City" / "Manchester United").
 */
public static class TeamMentions
{
    private const double GenericWeight = 0.25;
    private const int MinPrefix = 5;
    private const double SporBonus = 0.1;
    private const string Spor = "spor";

    private static readonly HashSet<string> Generic =
    [
        "city", "united", "real", "club", "athletic", "atletico", "sporting", "spor", "town", "county", "rovers", "wanderers", "albion",
        "fc", "cf", "sc", "ac", "as", "fk", "sk", "bk", "if", "de", "la", "al", "the", "und", "saint", "st", "union", "racing", "deportivo", "dynamo", "dinamo", "women",
        // Takım adı olduğu kadar günlük sözcük de olanlar ("kazanır mı", "nice match", "derby").
        "kazan", "nice", "derby", "reading"
    ];

    /// <summary>
    /// Maçın takımlarının soruda ne kadar geçtiği; 1 ve üzeri maçın sorulduğu anlamına gelir.
    /// </summary>
    /// <param name="question">Sorunun sözcükleri (Tokens).</param>
    /// <param name="homeTeam">Ev sahibi.</param>
    /// <param name="awayTeam">Deplasman takımı.</param>
    /// <returns>İki takımın eşleşen sözcüklerinin ağırlığı; ayırt edici sözcük geçmiyorsa 0.</returns>
    public static double Score(IReadOnlyList<string> question, string homeTeam, string awayTeam) =>
        TeamScore(question, homeTeam) + TeamScore(question, awayTeam);

    /// <summary>
    /// Metni aksansız, küçük harfli sözcüklere böler.
    /// </summary>
    /// <param name="text">Soru ya da takım adı.</param>
    /// <returns>Sözcükler.</returns>
    public static IReadOnlyList<string> Tokens(string text)
    {
        var decomposed = text.Replace('ı', 'i').Replace('İ', 'I').Normalize(NormalizationForm.FormD);
        var clean = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;

            clean.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }

        return clean.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private static double TeamScore(IReadOnlyList<string> question, string team)
    {
        double distinctive = 0, generic = 0;
        foreach (var part in Tokens(team).Distinct())
        {
            if (!question.Any(q => Same(q, part)))
                continue;

            if (Generic.Contains(part))
                generic += GenericWeight;
            else if (part.Length >= 3)
                distinctive += question.Any(q => part == q + Spor) ? 1 + SporBonus : 1;
        }

        return distinctive > 0 ? distinctive + generic : 0;
    }

    private static bool Same(string asked, string part) =>
        asked == part
        || (part.Length >= MinPrefix && asked.StartsWith(part, StringComparison.Ordinal) && !asked[part.Length..].StartsWith(Spor, StringComparison.Ordinal))
        || (asked.Length >= MinPrefix && part.StartsWith(asked, StringComparison.Ordinal));
}

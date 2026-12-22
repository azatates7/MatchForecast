using System.Globalization;
using System.Text;

namespace MatchForecast.Api.Services.Ask;

/*
 * Soruda adı geçen takımları bulur (AI çağrılmadan).
 * - Aksan ve büyük / küçük harf yok sayılır; Türkçe ekler kesme işaretinden sonra ("Trabzonspor'un") ya da bitişik ("Galatasarayın") olabilir.
 * - Kısaltılmış ad da tutar ("Trabzon" => Trabzonspor); en az 5 harf aranır.
 * - Sorudaki "Trabzonspor" adı "1461 Trabzon FK" sayılmaz: "spor" ek değil, başka kulübün adıdır. Yalnızca "Trabzon" yazılırsa Trabzonspor önce gelir (SporBonus).
 * - Birçok takımda geçen sözcükler (City, United, Real ...) tek başına eşleşme sayılmaz, yalnızca adayları ayırır ("Manchester City" / "Manchester United").
 * - Altyapı, ikinci takım ve kadın takımları ("Fenerbahçe U19", "Barcelona B", "Arsenal W") yalnızca soruda yazılırsa eşleşir: "Fenerbahçe" A takımıdır.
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

    // A takımı olmadığını gösteren sözcükler. Kısa olanlar yalnızca adın sonunda sayılır ("B 93" bir kulüp adıdır).
    private static readonly HashSet<string> WomenWords = ["women", "woman", "ladies", "w", "wfc", "kadin", "kadinlar", "frauen", "femenino", "feminine", "femminile"];
    private static readonly HashSet<string> SecondTeamWords = ["ii", "iii", "b", "reserves", "reserve", "youth", "primavera"];
    private static readonly HashSet<string> OnlyAtTheEnd = ["w", "b", "ii", "iii"];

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
        var parts = Tokens(team);
        var squad = SquadWord(parts);
        if (squad is not null && !AsksSquad(question, squad))
            return 0;

        // Sorulan altyapı / kadın takımı, aynı kulübün A takımından önce gelir.
        if (squad is not null)
            generic += GenericWeight;

        foreach (var part in parts.Where(p => p != squad).Distinct())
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

    // Takım adındaki "u19", "b", "w" gibi sözcük; A takımında null.
    private static string? SquadWord(IReadOnlyList<string> parts) =>
        parts.Where((part, i) => i > 0 && (IsAgeGroup(part) || ((WomenWords.Contains(part) || SecondTeamWords.Contains(part)) && (i == parts.Count - 1 || !OnlyAtTheEnd.Contains(part)))))
            .FirstOrDefault();

    // "U19", "U-19", "U 19" ve "19 yaş altı" aynı sayılır.
    private static bool AsksSquad(IReadOnlyList<string> question, string squad)
    {
        if (WomenWords.Contains(squad))
            return question.Any(WomenWords.Contains);

        if (!IsAgeGroup(squad))
            return question.Contains(squad);

        var age = squad[1..];

        return question.Contains(squad)
            || question.Where((word, i) => word == age && ((i > 0 && question[i - 1] == "u") || (i + 1 < question.Count && question[i + 1] == "yas"))).Any();
    }

    private static bool IsAgeGroup(string word) => word.Length == 3 && word[0] == 'u' && word[1] is ('1' or '2') && char.IsAsciiDigit(word[2]);

    private static bool Same(string asked, string part) =>
        asked == part
        || (part.Length >= MinPrefix && asked.StartsWith(part, StringComparison.Ordinal) && !asked[part.Length..].StartsWith(Spor, StringComparison.Ordinal))
        || (asked.Length >= MinPrefix && part.StartsWith(asked, StringComparison.Ordinal));
}

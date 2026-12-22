using MatchForecast.Models.Common;

namespace MatchForecast.Api.Services.Ask;

/*
 * Selam, hâl hatır ve teşekkür mesajlarına hazır cevap (AI çağrılmaz, günlük soru sınırından düşmez).
 * Mesajın tamamı bu kalıplardan oluşmalıdır: "Merhaba, Galatasaray maçı ne olur ?" normal soru olarak cevaplanır.
 */
public static class SmallTalk
{
    // Mesajda birden fazlası varsa büyük olan cevaplanır: "Merhaba, nasılsın ?" => hâl hatır.
    private enum Kind { Filler, Greeting, Thanks, Fine, HowAreYou }

    // Aksansız, küçük harfli sözcükler (TeamMentions.Tokens).
    private static readonly (Kind Kind, string[] Words)[] Phrases =
    [
        .. List(Kind.Greeting, "merhaba", "merhabalar", "selam", "selamlar", "selamun aleykum", "slm", "mrb", "gunaydin", "iyi gunler", "iyi aksamlar", "iyi geceler",
            "hi", "hello", "hey", "good morning", "good afternoon", "good evening", "hallo", "guten morgen", "guten tag", "guten abend", "servus"),
        .. List(Kind.HowAreYou, "nasilsin", "nasilsiniz", "nasil gidiyor", "naber", "ne haber", "iyi misin", "how are you", "how are you doing", "how is it going", "how s it going",
            "wie geht es dir", "wie geht s", "wie geht s dir", "wie gehts", "wie gehts dir"),
        .. List(Kind.Fine, "iyiyim", "iyi", "ben de iyiyim", "bende iyiyim", "i am fine", "i m fine", "i am good", "i m good", "fine", "mir geht es gut", "mir geht s gut", "gut"),
        .. List(Kind.Thanks, "tesekkurler", "tesekkur ederim", "tesekkur ederiz", "tesekkur", "sag ol", "sagol", "sag olun", "sagolun", "eyvallah", "tsk", "tskler",
            "thanks", "thank you", "thx", "danke", "danke dir", "danke schon", "dankeschon", "vielen dank"),
        .. List(Kind.Filler, "cok", "tamam", "tamamdir", "peki", "super", "ok", "okay", "sana", "size", "a lot", "very much", "so much", "sehr")
    ];

    private static readonly int LongestPhrase = Phrases.Max(p => p.Words.Length);

    /// <summary>
    /// Mesaj yalnızca selam, hâl hatır ya da teşekkürse hazır cevabı döner.
    /// </summary>
    /// <param name="message">Kullanıcının yazdığı mesaj.</param>
    /// <returns>Ekran dilinde cevap; soru içeren mesajda null.</returns>
    public static string? Reply(string message) => KindOf(TeamMentions.Tokens(message)) switch
    {
        Kind.Greeting => Lang.T("Merhaba, nasıl yardımcı olabilirim ?", "Hello, how can I help you ?", "Hallo, wie kann ich dir helfen ?"),
        Kind.HowAreYou => Lang.T("İyiyim, sen nasılsın ?", "I'm fine, how are you ?", "Mir geht es gut, und dir ?"),
        Kind.Fine => Lang.T("Sevindim, nasıl yardımcı olabilirim ?", "Glad to hear that, how can I help you ?", "Das freut mich, wie kann ich dir helfen ?"),
        Kind.Thanks => Lang.T("Rica ederim, başka sorun varsa alabilirim.", "You're welcome, I can take another question if you have one.",
            "Gern geschehen, du kannst gerne weitere Fragen stellen."),
        _ => null
    };

    private static Kind? KindOf(IReadOnlyList<string> words)
    {
        Kind? found = null;
        for (var i = 0; i < words.Count;)
        {
            if (Longest(words, i) is not { } phrase)
                return null;

            if (found is null || phrase.Kind > found)
                found = phrase.Kind;

            i += phrase.Words.Length;
        }

        return found;
    }

    private static (Kind Kind, string[] Words)? Longest(IReadOnlyList<string> words, int start)
    {
        for (var length = Math.Min(LongestPhrase, words.Count - start); length > 0; length--)
        {
            foreach (var phrase in Phrases)
            {
                if (phrase.Words.Length == length && phrase.Words.Select((word, i) => Same(words[start + i], word)).All(same => same))
                    return phrase;
            }
        }

        return null;
    }

    // Uzatılmış son harf de tutar: "selammm", "merhabaaa".
    private static bool Same(string typed, string word) =>
        typed == word || (typed.Length > word.Length && typed.StartsWith(word, StringComparison.Ordinal) && typed[word.Length..].All(c => c == word[^1]));

    private static IEnumerable<(Kind Kind, string[] Words)> List(Kind kind, params string[] phrases) =>
        phrases.Select(phrase => (kind, phrase.Split(' ')));
}

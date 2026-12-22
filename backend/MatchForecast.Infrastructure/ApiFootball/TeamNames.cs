using System.Text.Json;

namespace MatchForecast.Infrastructure.ApiFootball;

/*
 * API-Football'un yanlış yazdığı kulüp adları ve doğruları. Düzeltme cevabın ham metninde yapılır (ApiFootballOddsProvider.GetAsync): maç, kadro, puan durumu ve form aynı adı kullanır, ada göre eşleştirme bozulmaz.
 * Eski adla kaydedilmiş tahminler okunurken de düzeltilir (Fix). Yeni ad eklemek için listeye bir satır yeter.
 */
public static class TeamNames
{
    private static readonly (string Wrong, string Right)[] Corrections =
    [
        ("Muş Sport Klübü", "Muş Spor Kulübü"),
    ];

    /// <summary>
    /// Metindeki (düz metin ya da JSON) yanlış kulüp adlarını düzeltir; JSON'da kaçışlı yazılmış hali de tanınır.
    /// </summary>
    /// <param name="text">Ad, cümle ya da JSON metni.</param>
    /// <returns>Düzeltilmiş metin.</returns>
    public static string Fix(string text)
    {
        foreach (var (wrong, right) in Corrections)
        {
            text = text.Replace(wrong, right, StringComparison.Ordinal);
            // "Mu\u015f Sport Kl\u00fcb\u00fc": onaltılık harfler büyük ya da küçük olabilir.
            text = text.Replace(Escaped(wrong), Escaped(right), StringComparison.OrdinalIgnoreCase);
        }

        return text;
    }

    /// <summary>
    /// Kulübün veritabanında geçebilecek adları: doğru ad ve eski kayıtlardaki yanlış yazımı.
    /// </summary>
    /// <param name="name">Kulüp adı.</param>
    /// <returns>Aynı kulübün adları.</returns>
    public static IEnumerable<string> Variants(string name) =>
        Corrections.Where(c => c.Right == name).Select(c => c.Wrong).Prepend(name);

    private static string Escaped(string name) => JsonEncodedText.Encode(name).ToString();
}

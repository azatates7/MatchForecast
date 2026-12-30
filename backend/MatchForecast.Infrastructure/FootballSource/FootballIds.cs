namespace MatchForecast.Infrastructure.FootballSource;

/*
 * API-Football karşılığı olmayan Bzzoiro kayıtlarının uygulamadaki numarası: Offset + Bzzoiro numarası. API-Football numaraları birkaç milyonu geçmediği için çakışmaz.
 * Sitelerde takım logosu aynı kuralla seçilir (Absences.ts / absences.ts: teamLogo), Java'da FootballMedia.
 */
public static class FootballIds
{
    public const int Offset = 1_000_000_000;

    public static bool IsBzzoiro(int id) => id >= Offset;

    /// <summary>
    /// Oyuncunun fotoğraf adresi; numara hangi kaynağınsa onun görseli.
    /// </summary>
    /// <param name="id">Uygulamadaki oyuncu numarası.</param>
    /// <returns>Görsel adresi.</returns>
    public static string PlayerPhoto(int id) => IsBzzoiro(id)
        ? $"https://sports.bzzoiro.com/img/player/{id - Offset}/"
        : $"https://media.api-sports.io/football/players/{id}.png";

    public static string TeamLogo(int id) => IsBzzoiro(id)
        ? $"https://sports.bzzoiro.com/img/team/{id - Offset}/"
        : $"https://media.api-sports.io/football/teams/{id}.png";
}

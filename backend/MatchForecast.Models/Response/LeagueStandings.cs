namespace MatchForecast.Models.Response;

/// <summary>
/// Puan durumunda bir takımın satırı.
/// </summary>
/// <param name="Rank">Sıra.</param>
/// <param name="TeamId">API-Football takım numarası; yoksa null.</param>
/// <param name="Team">Takım adı.</param>
/// <param name="Logo">Takım logosunun adresi; yoksa null.</param>
/// <param name="Played">Oynanan maç.</param>
/// <param name="Win">Galibiyet.</param>
/// <param name="Draw">Beraberlik.</param>
/// <param name="Lose">Mağlubiyet.</param>
/// <param name="GoalsFor">Atılan gol.</param>
/// <param name="GoalsAgainst">Yenen gol.</param>
/// <param name="GoalsDiff">Averaj.</param>
/// <param name="Points">Puan.</param>
/// <param name="Form">Son maçlar, en eskiden en yeniye ("WWDLW"); yoksa null.</param>
/// <param name="Description">
/// Bölge açıklaması (ör. "Promotion - Champions League"); yoksa null.
/// Canlı tabloda sıraya aittir.
/// </param>
/// <param name="LiveScore">Takımın oynanan maçının anlık skoru, kendi golü önce ("2-1" = önde); canlı maçı yoksa null.</param>
/// <param name="LiveVs">Canlı maçtaki rakip; canlı maçı yoksa null.</param>
/// <param name="LiveMinute">Canlı maçın dakikası; devre arasında null olabilir.</param>
/// <param name="RankChange">Canlı skorlarla sıra değişimi (+ yükseldi, − düştü); canlı maç yoksa null.</param>
/// <param name="Home">
/// İç saha maçları (maç, attığı, yediği); API vermezse null.
/// Form satırı bunlardan hesaplanır.
/// </param>
/// <param name="Away">Deplasman maçları (maç, attığı, yediği); API vermezse null.</param>
public sealed record StandingRow(
    int Rank,
    int? TeamId,
    string Team,
    string? Logo,
    int Played,
    int Win,
    int Draw,
    int Lose,
    int GoalsFor,
    int GoalsAgainst,
    int GoalsDiff,
    int Points,
    string? Form,
    string? Description,
    string? LiveScore = null,
    string? LiveVs = null,
    int? LiveMinute = null,
    int? RankChange = null,
    VenueRecord? Home = null,
    VenueRecord? Away = null);

// Puan durumundaki iç saha / deplasman bölümü (API-Football standings "home" / "away").
public sealed record VenueRecord(int Played, int GoalsFor, int GoalsAgainst);

/// <summary>
/// Maçın liginin puan durumu (API-Football /standings).
/// </summary>
/// <remarks>
/// Grup / konferans varsa maçın takımlarının bulunduğu grup, bulunamazsa ilk grup.
/// Lig usulü olmayan turnuvada (kupa, eleme) yoktur.
/// </remarks>
/// <param name="League">Lig adı.</param>
/// <param name="Group">Grup / konferans adı; tek tablolu ligde null.</param>
/// <param name="Rows">Tablo satırları, sıraya göre.</param>
/// <param name="Live">true: tabloya ligin oynanan maçlarının anlık skorları işlendi (canlı puan durumu).</param>
public sealed record LeagueStandings(string League, string? Group, IReadOnlyList<StandingRow> Rows, bool Live = false);
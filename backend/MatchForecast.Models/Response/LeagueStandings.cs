namespace MatchForecast.Models.Response;

/*
 * Maçın liginin puan durumu (API-Football /standings). Grup / konferans varsa maçın takımlarının bulunduğu grup,
 * bulunamazsa ilk grup. Lig usulü olmayan turnuvada (kupa, eleme) yoktur.
 */
/// <param name="Form">Son maçlar, en eskiden en yeniye ("WWDLW"); yoksa null.</param>
/// <param name="Description">Bölge açıklaması (ör. "Promotion - Champions League"); yoksa null. Canlı tabloda sıraya aittir.</param>
/// <param name="LiveScore">Takımın oynanan maçının anlık skoru, kendi golü önce ("2-1" = önde); canlı maçı yoksa null.</param>
/// <param name="LiveVs">Canlı maçtaki rakip; LiveMinute: maçın dakikası (devre arasında null olabilir).</param>
/// <param name="RankChange">Canlı skorlarla sıra değişimi (+ yükseldi, − düştü); canlı maç yoksa null.</param>
/// <param name="Home">İç saha maçları (maç, attığı, yediği); Away: deplasman. API vermezse null. Form satırı bunlardan hesaplanır.</param>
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

// Live: tabloya ligin oynanan maçlarının anlık skorları işlendi (canlı puan durumu).
public sealed record LeagueStandings(string League, string? Group, IReadOnlyList<StandingRow> Rows, bool Live = false);
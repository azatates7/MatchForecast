namespace MatchForecast.Models.Response;

/// <summary>
/// Maç özeti (API-Football fixture): takımlar, başlama saati, durum ve skor.
/// </summary>
/// <param name="Id">API-Football maç numarası (fixture.id).</param>
/// <param name="Kickoff">Başlama saati.</param>
/// <param name="League">Lig adı.</param>
/// <param name="Country">Ligin ülkesi.</param>
/// <param name="HomeTeam">Ev sahibi takım.</param>
/// <param name="AwayTeam">Deplasman takımı.</param>
/// <param name="Status">API-Football durum kodu (fixture.status.short; ör. "NS", "1H", "HT", "FT").</param>
/// <param name="Elapsed">Devam eden maçta oynanan dakika (API-Football fixture.status.elapsed); başlamamış maçta null.</param>
/// <param name="ElapsedExtra">Uzatma dakikası (fixture.status.extra), ör. 45+2 için 2; yoksa null.</param>
/// <param name="Referee">Atanan hakem (API-Football fixture.referee, ülke eki atılmış); açıklanmadıysa null.</param>
/// <param name="HomeGoals">
/// Skor (API-Football goals.home); maç başlamadıysa null.
/// Liste önbelleği kadar gecikmeli olabilir.
/// </param>
/// <param name="AwayGoals">Skor (API-Football goals.away); maç başlamadıysa null.</param>
/// <param name="HomeTeamId">
/// API-Football takım id'si (teams.home.id); kadro (eksik oyuncu fotoğrafı/mevkisi) için.
/// Eski önbellekte veya diğer sağlayıcılarda null.
/// </param>
/// <param name="AwayTeamId">API-Football takım id'si (teams.away.id); yoksa null.</param>
/// <param name="HalftimeHome">İlk yarı skoru (score.halftime.home); ilk yarı bitmediyse null.</param>
/// <param name="HalftimeAway">İlk yarı skoru (score.halftime.away); ilk yarı bitmediyse null.</param>
/// <param name="VenueName">Stat adı (fixture.venue.name); açıklanmadıysa null.</param>
/// <param name="RefereeCountry">Hakemin ülkesinin bayrak kodu (fixture.referee'deki ülke ekinden, ör. "tr", "gb-eng"); bilinmiyorsa null.</param>
/// <param name="LeagueId">
/// API-Football lig numarası (league.id); puan durumu için.
/// Eski önbellekte null.
/// </param>
/// <param name="Season">
/// Sezon (league.season, ör. 2026); puan durumu için.
/// Eski önbellekte null.
/// </param>
/// <param name="VenueCity">
/// Statın şehri (fixture.venue.city); hava durumu bu şehir için alınır.
/// Yoksa null.
/// </param>
/// <param name="Round">
/// Turnuva aşaması (league.round, ör. "Regular Season - 15", "Round of 16", "Final"); tahmin prompt'una yazılır.
/// Eski önbellekte null.
/// </param>
public sealed record MatchSummary(
    int Id,
    DateTimeOffset Kickoff,
    string League,
    string Country,
    string HomeTeam,
    string AwayTeam,
    string Status,
    int? Elapsed = null,
    int? ElapsedExtra = null,
    string? Referee = null,
    int? HomeGoals = null,
    int? AwayGoals = null,
    int? HomeTeamId = null,
    int? AwayTeamId = null,
    int? HalftimeHome = null,
    int? HalftimeAway = null,
    string? VenueName = null,
    string? VenueCity = null,
    string? RefereeCountry = null,
    int? LeagueId = null,
    int? Season = null,
    string? Round = null);
using MatchForecast.Models.Response;

namespace MatchForecast.Infrastructure.ApiFootball;

public interface IOddsProvider
{
    Task<IReadOnlyList<MatchSummary>> GetMatchesAsync(DateOnly date, CancellationToken ct);
    Task<IReadOnlyList<MatchSummary>> GetPopularMatchesAsync(DateOnly date, int count, CancellationToken ct);
    Task<MatchSummary?> GetMatchAsync(int fixtureId, CancellationToken ct);

    // Maç öncesi oranlar (bahis şirketlerinin ortalaması, marj çıkarılmış). Oran yoksa veya sağlayıcı desteklemiyorsa null.
    Task<MarketOdds?> GetMarketOddsAsync(int fixtureId, CancellationToken ct);

    // Takımın güncel kadrosu (eksik oyuncu mevkisi ve fotoğrafı için). Sağlayıcı desteklemiyorsa veya kadro yoksa boş liste.
    Task<IReadOnlyList<SquadPlayer>> GetSquadAsync(int teamId, CancellationToken ct);

    // Takımın şu anki teknik direktörünün adı; bilinmiyorsa null.
    Task<string?> GetCoachAsync(int teamId, CancellationToken ct);

    // Maçın resmi ilk 11'leri (Kind = Official); henüz açıklanmadıysa veya sağlayıcı desteklemiyorsa boş liste.
    Task<IReadOnlyList<TeamLineup>> GetLineupsAsync(int fixtureId, CancellationToken ct);

    // Bitmiş maçın resmi ilk 11'leri; değişmeyecekleri için uzun önbelleklenir. Yoksa veya sağlayıcı desteklemiyorsa boş liste.
    Task<IReadOnlyList<TeamLineup>> GetFinishedLineupsAsync(int fixtureId, CancellationToken ct);

    // Maça özel eksik oyuncular (cezalı, sakat, şüpheli; API-Football /injuries). Sağlayıcı desteklemiyorsa ya da kayıt yoksa boş liste.
    Task<IReadOnlyList<FixtureInjury>> GetInjuriesAsync(int fixtureId, CancellationToken ct);

    // Canlı veya bitmiş maçın olayları (gol, asist, kart, oyuncu değişikliği, penaltı, VAR); başlamamışsa boş liste.
    Task<IReadOnlyList<MatchEvent>> GetEventsAsync(MatchSummary match, CancellationToken ct);

    // Canlı veya bitmiş maçın takım istatistikleri (şut, topa sahip olma, korner, kart, xG); devre arasında ilk yarınınkiler.
    // Başlamamışsa, sağlayıcı desteklemiyorsa veya veri yoksa null.
    Task<MatchStatistics?> GetStatisticsAsync(MatchSummary match, CancellationToken ct);

    // Bitmiş maçta oyuncu puanları (iki takım); maç bitmediyse, sağlayıcı desteklemiyorsa ya da puan yoksa null.
    Task<MatchPlayerRatings?> GetPlayerRatingsAsync(MatchSummary match, CancellationToken ct);

    // Maçın liginin puan durumu (maçın grubu); lig / sezon bilinmiyorsa, turnuva lig usulü değilse ya da veri yoksa null.
    Task<LeagueStandings?> GetStandingsAsync(MatchSummary match, CancellationToken ct);

    // Takımın son oynanmış resmi maçları (en yeni önce; hazırlık maçları hariç), form için. Desteklenmiyorsa boş liste.
    Task<IReadOnlyList<TeamRecentMatch>> GetRecentMatchesAsync(int teamId, CancellationToken ct);

    // Takımın oynanacak sonraki resmi maçları (en yakın önce; hazırlık maçları hariç), maçın önceliği için. Desteklenmiyorsa boş liste.
    Task<IReadOnlyList<TeamNextMatch>> GetNextMatchesAsync(int teamId, CancellationToken ct);

    // Takımın oyuncularının bu sezonki toplam istatistiği (tüm turnuvalar); gerekçe kartındaki kilit oyuncu ve oyuncu formu için.
    // Desteklenmiyorsa ya da veri yoksa boş liste.
    Task<IReadOnlyList<PlayerSeasonStats>> GetPlayerSeasonStatsAsync(int teamId, int season, CancellationToken ct);

    // Ligin bu sezon bitmiş maçları (hakem adı, takımlar, skor), hakem istatistiği için. Desteklenmiyorsa ya da veri yoksa boş liste.
    Task<IReadOnlyList<RefereeFixture>> GetSeasonFixturesAsync(int leagueId, int season, CancellationToken ct);

    // Bitmiş maçların kart ve penaltı sayıları (maç olaylarından). Olayı alınamayan maç listede olmaz; desteklenmiyorsa boş liste.
    Task<IReadOnlyList<FixtureDiscipline>> GetFixtureDisciplineAsync(IReadOnlyList<int> fixtureIds, CancellationToken ct);
}
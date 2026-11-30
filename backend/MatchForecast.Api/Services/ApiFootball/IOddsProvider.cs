using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.ApiFootball;

public interface IOddsProvider
{
    Task<IReadOnlyList<MatchSummary>> GetMatchesAsync(DateOnly date, CancellationToken ct);
    Task<IReadOnlyList<MatchSummary>> GetPopularMatchesAsync(DateOnly date, int count, CancellationToken ct);
    Task<MatchSummary?> GetMatchAsync(int fixtureId, CancellationToken ct);

    // Maç öncesi oranlar (bahis şirketlerinin ortalaması, marj çıkarılmış). Oran yoksa veya sağlayıcı desteklemiyorsa null.
    Task<MarketOdds?> GetMarketOddsAsync(int fixtureId, CancellationToken ct);

    // Takımın güncel kadrosu (eksik oyuncu mevkisi ve fotoğrafı için). Sağlayıcı desteklemiyorsa veya kadro yoksa boş liste.
    Task<IReadOnlyList<SquadPlayer>> GetSquadAsync(int teamId, CancellationToken ct);
}
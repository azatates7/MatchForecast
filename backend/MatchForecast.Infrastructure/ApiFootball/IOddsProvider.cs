using MatchForecast.Models.Response;

namespace MatchForecast.Infrastructure.ApiFootball;

public interface IOddsProvider
{
    Task<IReadOnlyList<MatchSummary>> GetMatchesAsync(DateOnly date, CancellationToken cancellationToken);
    // Günün bütün maçları, önbelleğe alınmadan (haftalık fikstür dosyası için).
    Task<IReadOnlyList<MatchSummary>> GetDayFixturesAsync(DateOnly date, CancellationToken cancellationToken);
    Task<IReadOnlyList<MatchSummary>> GetPopularMatchesAsync(DateOnly date, int count, CancellationToken cancellationToken);
    Task<MatchSummary?> GetMatchAsync(int fixtureId, CancellationToken cancellationToken);

    // Maç öncesi oranlar (bahis şirketlerinin ortalaması, marj çıkarılmış). Oran yoksa veya sağlayıcı desteklemiyorsa null.
    Task<MarketOdds?> GetMarketOddsAsync(int fixtureId, CancellationToken cancellationToken);

    // Takımın güncel kadrosu (eksik oyuncu mevkisi ve fotoğrafı için). Sağlayıcı desteklemiyorsa veya kadro yoksa boş liste.
    Task<IReadOnlyList<SquadPlayer>> GetSquadAsync(int teamId, CancellationToken cancellationToken);

    // Takımın şu anki teknik direktörünün adı; bilinmiyorsa null.
    Task<string?> GetCoachAsync(int teamId, CancellationToken cancellationToken);

    // Takımın teknik direktör kaydı: şu anki hoca, göreve başlama tarihi ve bu takımdaki görevi bitmiş (ayrılan) hocalar. Sağlayıcı desteklemiyorsa null.
    Task<TeamCoachRecord?> GetCoachRecordAsync(int teamId, CancellationToken cancellationToken);

    // Maçın resmi ilk 11'leri (Kind = Official); henüz açıklanmadıysa veya sağlayıcı desteklemiyorsa boş liste.
    Task<IReadOnlyList<TeamLineup>> GetLineupsAsync(int fixtureId, CancellationToken cancellationToken);

    // Bitmiş maçın resmi ilk 11'leri; değişmeyecekleri için uzun önbelleklenir. Yoksa veya sağlayıcı desteklemiyorsa boş liste.
    Task<IReadOnlyList<TeamLineup>> GetFinishedLineupsAsync(int fixtureId, CancellationToken cancellationToken);

    // Maça özel eksik oyuncular (cezalı, sakat, şüpheli; API-Football /injuries). Sağlayıcı desteklemiyorsa ya da kayıt yoksa boş liste.
    Task<IReadOnlyList<FixtureInjury>> GetInjuriesAsync(int fixtureId, CancellationToken cancellationToken);

    // Canlı veya bitmiş maçın olayları (gol, asist, kart, oyuncu değişikliği, penaltı, VAR); başlamamışsa boş liste.
    Task<IReadOnlyList<MatchEvent>> GetEventsAsync(MatchSummary match, CancellationToken cancellationToken);

    // Birden çok maçın güncel durumu, skoru ve olayları tek istekte (en fazla 20 maç); önbelleğe bakılmaz. Bulunamayan maç listede olmaz.
    Task<IReadOnlyList<LiveSnapshot>> GetLiveSnapshotsAsync(IReadOnlyCollection<int> fixtureIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<LiveSnapshot>>([]);

    // Canlı veya bitmiş maçın takım istatistikleri (şut, topa sahip olma, korner, kart, xG); devre arasında ilk yarınınkiler.
    // Başlamamışsa, sağlayıcı desteklemiyorsa veya veri yoksa null.
    Task<MatchStatistics?> GetStatisticsAsync(MatchSummary match, CancellationToken cancellationToken);

    // Bitmiş maçta oyuncu puanları (iki takım); maç bitmediyse, sağlayıcı desteklemiyorsa ya da puan yoksa null.
    Task<MatchPlayerRatings?> GetPlayerRatingsAsync(MatchSummary match, CancellationToken cancellationToken);

    // Bitmiş maçın iki takımının xG'si (son 5 maç ortalaması için); önbellekli, biten maç için bir kez istek. Sağlayıcı o maça xG vermiyorsa değerler null; desteklenmiyorsa null.
    Task<MatchXg?> GetMatchXgAsync(int fixtureId, CancellationToken cancellationToken) => Task.FromResult<MatchXg?>(null);

    // Maçın liginin puan durumu (maçın grubu); lig / sezon bilinmiyorsa, turnuva lig usulü değilse ya da veri yoksa null.
    Task<LeagueStandings?> GetStandingsAsync(MatchSummary match, CancellationToken cancellationToken);

    // Takımın son oynanmış resmi maçları (en yeni önce; hazırlık maçları hariç), form için. Desteklenmiyorsa boş liste.
    Task<IReadOnlyList<TeamRecentMatch>> GetRecentMatchesAsync(int teamId, CancellationToken cancellationToken);

    // İki takımın aradaki son oynanmış resmi maçları, homeTeamId'nin gözünden (en yeni önce; hazırlık maçları hariç). Desteklenmiyorsa boş liste.
    Task<IReadOnlyList<TeamRecentMatch>> GetHeadToHeadAsync(int homeTeamId, int awayTeamId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TeamRecentMatch>>([]);

    // Takımın oynanacak sonraki resmi maçları (en yakın önce; hazırlık maçları hariç), maçın önceliği için. Desteklenmiyorsa boş liste.
    Task<IReadOnlyList<TeamNextMatch>> GetNextMatchesAsync(int teamId, CancellationToken cancellationToken);

    // Takımın oyuncularının bu sezonki toplam istatistiği (tüm turnuvalar); gerekçe kartındaki kilit oyuncu ve oyuncu formu için.
    // Desteklenmiyorsa ya da veri yoksa boş liste.
    Task<IReadOnlyList<PlayerSeasonStats>> GetPlayerSeasonStatsAsync(int teamId, int season, CancellationToken cancellationToken);

    // Ligin bu sezon bitmiş maçları (hakem adı, takımlar, skor), hakem istatistiği için. Desteklenmiyorsa ya da veri yoksa boş liste.
    Task<IReadOnlyList<RefereeFixture>> GetSeasonFixturesAsync(int leagueId, int season, CancellationToken cancellationToken);

    // Ligin verilen bitmiş maçlarının xG, korner ve sarı kart sayıları (sezon ortalamaları için). Her maç bir kez istenir, sonuç saklanır; desteklenmiyorsa boş liste.
    Task<IReadOnlyList<FixtureStats>> GetSeasonStatsAsync(int leagueId, int season, IReadOnlyList<RefereeFixture> fixtures, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<FixtureStats>>([]);

    // Bitmiş maçların kart ve penaltı sayıları (maç olaylarından). Olayı alınamayan maç listede olmaz; desteklenmiyorsa boş liste.
    Task<IReadOnlyList<FixtureDiscipline>> GetFixtureDisciplineAsync(IReadOnlyList<int> fixtureIds, CancellationToken cancellationToken);
}

/// <summary>
/// Takımın teknik direktör kaydı (API-Football /coachs).
/// </summary>
/// <remarks>
/// - Current: bu takımdaki görevi bitmemiş hoca (birden fazlaysa en son başlayan); CurrentSince onun başlangıç tarihi.
/// - Former: bu takımdaki görevi bitmiş ve şu an yeniden başında olmayan hocalar (istifa / görevden alma kaydı düşmüşse ayrılan hoca burada görünür).
/// </remarks>
public sealed record TeamCoachRecord(string? Current, DateOnly? CurrentSince, IReadOnlyList<string> Former);
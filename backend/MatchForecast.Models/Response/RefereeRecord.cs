namespace MatchForecast.Models.Response;

/// <summary>
/// Ligin bu sezon bitmiş bir maçı (API-Football fixtures?league=&amp;season=), hakem istatistiği ve sezon ortalamaları (SeasonRatings) için.
/// </summary>
/// <param name="FixtureId">API-Football maç numarası.</param>
/// <param name="Kickoff">Başlama zamanı.</param>
/// <param name="Referee">Hakem adı (ülke eki atılmış); bilinmiyorsa null.</param>
/// <param name="HomeTeamId">Ev sahibinin API-Football numarası.</param>
/// <param name="HomeTeam">Ev sahibi.</param>
/// <param name="AwayTeamId">Deplasman takımının API-Football numarası.</param>
/// <param name="AwayTeam">Deplasman takımı.</param>
/// <param name="HomeGoals">Ev sahibinin golü (normal süre ve uzatma).</param>
/// <param name="AwayGoals">Deplasman takımının golü (normal süre ve uzatma).</param>
/// <param name="FirstHalfHome">Ev sahibinin ilk yarı golü; bilinmiyorsa null.</param>
/// <param name="FirstHalfAway">Deplasman takımının ilk yarı golü; bilinmiyorsa null.</param>
public sealed record RefereeFixture(
    int FixtureId,
    DateTimeOffset Kickoff,
    string? Referee,
    int? HomeTeamId,
    string HomeTeam,
    int? AwayTeamId,
    string AwayTeam,
    int? HomeGoals,
    int? AwayGoals,
    int? FirstHalfHome = null,
    int? FirstHalfAway = null);

/// <summary>
/// Bitmiş maçın kart ve penaltı sayıları, takım tarafına göre (maç olaylarından; penaltı atışları sayılmaz).
/// </summary>
/// <param name="FixtureId">API-Football maç numarası.</param>
/// <param name="HomeYellow">Ev sahibinin sarı kartları.</param>
/// <param name="AwayYellow">Deplasman takımının sarı kartları.</param>
/// <param name="HomeRed">Ev sahibinin kırmızı kartları (ikinci sarıdan kırmızı dahil).</param>
/// <param name="AwayRed">Deplasman takımının kırmızı kartları (ikinci sarıdan kırmızı dahil).</param>
/// <param name="HomePenalties">Ev sahibine verilen penaltılar (atılan ve kaçan).</param>
/// <param name="AwayPenalties">Deplasman takımına verilen penaltılar (atılan ve kaçan).</param>
public sealed record FixtureDiscipline(
    int FixtureId,
    int HomeYellow,
    int AwayYellow,
    int HomeRed,
    int AwayRed,
    int HomePenalties,
    int AwayPenalties);

/// <summary>
/// Hakemin bu sezon bu ligde yönettiği maçların maç türüne göre özeti (API-Football; AI kullanılmaz).
/// </summary>
/// <remarks>
/// Maç türü takım gücünden: güçlü takım listesi, küme düşme hattı ya da UEFA / FIFA sıralaması (TeamStrength).
/// </remarks>
/// <param name="Referee">Hakem adı.</param>
/// <param name="League">Lig adı.</param>
/// <param name="MatchCategory">Bu maçın türü (RefereeCategories); sıra bilinmiyorsa ya da türe girmiyorsa null.</param>
/// <param name="Categories">Önce tümü (All), ardından en az bir maçı olan türler.</param>
public sealed record RefereeRecord(
    string Referee,
    string League,
    string? MatchCategory,
    IReadOnlyList<RefereeCategoryStats> Categories);

/// <summary>
/// Hakemin bir maç türündeki maçları; "üst" takım seviyesi yüksek olan, aynı seviyede puan durumunda yukarıdaki takımdır.
/// </summary>
/// <remarks>
/// Kart ve penaltı alanları yalnızca olayları alınabilen maçlardan hesaplanır; hiçbiri yoksa null.
/// Ev sahibi / deplasman alanları takım gücünden bağımsızdır, skoru bilinen bütün maçlardan hesaplanır.
/// Bu alanlar sonradan eklendi; eski önbellek kayıtlarında varsayılan değerleriyle (0 / null) gelir.
/// </remarks>
/// <param name="Category">Maç türü (RefereeCategories).</param>
/// <param name="Matches">Maç sayısı.</param>
/// <param name="GoalsPerMatch">Maç başına gol.</param>
/// <param name="YellowPerMatch">Maç başına sarı kart.</param>
/// <param name="RedPerMatch">Maç başına kırmızı kart.</param>
/// <param name="PenaltiesPerMatch">Maç başına penaltı.</param>
/// <param name="StrongerWins">Üst takımın galibiyetleri.</param>
/// <param name="StrongerDraws">Beraberlikler (üst takım belliyken).</param>
/// <param name="StrongerLosses">Üst takımın mağlubiyetleri.</param>
/// <param name="StrongerYellowPerMatch">Üst takımın maç başı sarı kartı.</param>
/// <param name="WeakerYellowPerMatch">Alt takımın maç başı sarı kartı.</param>
/// <param name="StrongerPenalties">Üst takıma verilen penaltı sayısı.</param>
/// <param name="WeakerPenalties">Alt takıma verilen penaltı sayısı.</param>
/// <param name="HomeWins">Ev sahibinin galibiyetleri.</param>
/// <param name="HomeDraws">Beraberlikler.</param>
/// <param name="HomeLosses">Ev sahibinin mağlubiyetleri.</param>
/// <param name="HomeYellowPerMatch">Ev sahibinin maç başı sarı kartı.</param>
/// <param name="AwayYellowPerMatch">Deplasman takımının maç başı sarı kartı.</param>
/// <param name="HomePenalties">Ev sahibine verilen penaltı sayısı.</param>
/// <param name="AwayPenalties">Deplasman takımına verilen penaltı sayısı.</param>
public sealed record RefereeCategoryStats(
    string Category,
    int Matches,
    double? GoalsPerMatch,
    double? YellowPerMatch,
    double? RedPerMatch,
    double? PenaltiesPerMatch,
    int StrongerWins,
    int StrongerDraws,
    int StrongerLosses,
    double? StrongerYellowPerMatch,
    double? WeakerYellowPerMatch,
    int? StrongerPenalties,
    int? WeakerPenalties,
    int HomeWins = 0,
    int HomeDraws = 0,
    int HomeLosses = 0,
    double? HomeYellowPerMatch = null,
    double? AwayYellowPerMatch = null,
    int? HomePenalties = null,
    int? AwayPenalties = null);

/// <summary>
/// Hakem istatistiğindeki maç türleri.
/// </summary>
public static class RefereeCategories
{
    // Bütün maçlar.
    public const string All = "All";

    // İki güçlü takım (derbi / büyük maç).
    public const string BigMatch = "BigMatch";

    public const string StrongVsAverage = "StrongVsAverage";

    public const string StrongVsWeak = "StrongVsWeak";

    public const string AverageVsAverage = "AverageVsAverage";

    public const string AverageVsWeak = "AverageVsWeak";

    public const string WeakVsWeak = "WeakVsWeak";
}
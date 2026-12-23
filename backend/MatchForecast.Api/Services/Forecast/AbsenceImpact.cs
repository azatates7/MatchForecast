using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Eksik oyuncunun takımdaki ağırlığı, sezon istatistiğinden (API-Football players):
 * - ContributionShare: takımın gol + asistlerindeki payı. MinutesShare: en çok oynayan oyuncunun süresine göre payı.
 * - GoalFactor: kesin eksiklerin toplam payı × Forecast:AbsenceWeight kadar takımın gol beklentisi düşer. Uzun süredir sakat oyuncunun payı zaten küçüktür, çift sayılmaz.
 * Katsayı (0,2) 1.654 takım maçından ölçüldü: gol + asistin %30'undan fazlası eksikken takımlar beklenenin yaklaşık %10 altında gol attı.
 * - OpponentFactor: düzenli kaleci ve savunma oyuncusu eksikse rakibin gol beklentisi hafifçe artar. Ölçümde (4.058 takım maçı) etki küçük ve belirsiz çıktı, katsayılar bu yüzden düşüktür.
 */
public static class AbsenceImpact
{
    // Az golde tek bir gol büyük pay görünür; pay hesaplanmaz.
    private const int MinContributions = 5;
    // Süre payı bundan düşük kaleci yedektir, yokluğu sayılmaz.
    private const double RegularKeeperMinutes = 0.6;
    // Sahadaki savunma oyuncusu sayısı: süre payları toplamı buna bölününce savunmanın eksik kısmı çıkar.
    private const double Defenders = 4;

    /// <summary>
    /// Eksik oyunculara gol ve süre payını yazar.
    /// </summary>
    /// <param name="players">Eksik oyuncular (iki takım).</param>
    /// <param name="team">Payı yazılacak takım.</param>
    /// <param name="stats">Takımın oyuncularının sezon istatistiği.</param>
    /// <returns>Payları dolu liste; istatistiği bulunamayan oyuncu değişmez.</returns>
    public static IReadOnlyList<TeamAbsence> WithShares(IReadOnlyList<TeamAbsence> players, string team, IReadOnlyList<PlayerSeasonStats> stats)
    {
        if (stats.Count == 0)
            return players;

        var contributions = stats.Sum(s => s.Goals + s.Assists);
        var minutes = stats.Max(s => s.Minutes);

        return players.Select(p =>
        {
            var own = p.Team != team ? null
                : stats.FirstOrDefault(s => p.PlayerId is not null && s.PlayerId == p.PlayerId)
                  ?? stats.FirstOrDefault(s => string.Equals(s.Name, p.Player, StringComparison.OrdinalIgnoreCase));

            return own is null ? p : p with
            {
                ContributionShare = contributions >= MinContributions ? Math.Round((own.Goals + own.Assists) / (double)contributions, 2) : null,
                MinutesShare = minutes > 0 ? Math.Round(own.Minutes / (double)minutes, 2) : null
            };
        }).ToList();
    }

    /// <summary>
    /// Takımın gol beklentisinin çarpanı; şüpheli oyuncular sayılmaz.
    /// </summary>
    /// <param name="players">Eksik oyuncular (iki takım).</param>
    /// <param name="team">Takım.</param>
    /// <param name="weight">Forecast:AbsenceWeight.</param>
    /// <returns>0 ile 1 arasında çarpan; eksik yoksa 1.</returns>
    public static double GoalFactor(IReadOnlyList<TeamAbsence> players, string team, double weight)
    {
        var share = players.Where(p => p.Team == team && p.Status != TeamAbsence.Doubtful).Sum(p => p.ContributionShare ?? 0);

        return 1 - Math.Clamp(weight, 0, 1) * Math.Min(1, share);
    }

    /// <summary>
    /// Takımın kaleci ve savunma eksikleri yüzünden rakibinin gol beklentisinin çarpanı; şüpheli oyuncular sayılmaz.
    /// </summary>
    /// <param name="players">Eksik oyuncular (iki takım).</param>
    /// <param name="team">Eksikleri sayılan takım.</param>
    /// <param name="keeperWeight">Forecast:KeeperAbsenceWeight.</param>
    /// <param name="defenceWeight">Forecast:DefenceAbsenceWeight.</param>
    /// <param name="keeperRested">Resmi 11'de yedek kaleci varsa true (LineupStrength.KeeperRested); bilinmiyorsa null, eksik listesine bakılır.</param>
    /// <returns>1 ya da biraz üstü.</returns>
    public static double OpponentFactor(IReadOnlyList<TeamAbsence> players, string team, double keeperWeight, double defenceWeight, bool? keeperRested = null)
    {
        var certain = players.Where(p => p.Team == team && p.Status != TeamAbsence.Doubtful).ToList();
        var keeper = keeperRested ?? certain.Any(p => p.Position == SquadPlayer.Goalkeeper && p.MinutesShare >= RegularKeeperMinutes);
        var defence = Math.Min(1, certain.Where(p => p.Position == SquadPlayer.Defender).Sum(p => p.MinutesShare ?? 0) / Defenders);

        return 1 + (keeper ? Math.Clamp(keeperWeight, 0, 1) : 0) + Math.Clamp(defenceWeight, 0, 1) * defence;
    }
}

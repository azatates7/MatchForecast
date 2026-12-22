using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Takımın son 5 resmi maçının xG ortalaması (sezon geneli değil, kayan pencere).
 * - Pencere: form tablosundakiyle aynı maçlar (API-Football "fixtures?team=&last=20", hazırlık hariç); bu maçtan önce oynanmış en yeni 5'i. Lig, kupa ve Avrupa maçları karışık: sezonun tamamı ya da yalnızca bu turnuva değil.
 * - Her maçın xG'si fixtures/statistics'ten (bir istekte iki takım; MatchXg, kalıcı önbellek): takımın ürettiği (XgFor) ve rakibe verdiği (XgAgainst).
 * - xG vermeyen maç (sağlayıcı o ligde sunmuyor) ortalamaya girmez; en az MinMatches maçın verisi yoksa hiçbir şey yazılmaz (null), değer uydurulmaz.
 * - Hiç maç yoksa (yeni takım, sezon başı, veri yok) null: form satırı hiç çıkmaz.
 * Ekranda gösterilir ve prompt'taki form satırına yazılır. Gol beklentisi (SeasonRatings) sezonun bütün maçlarının xG'sini ayrıca kullanır.
 */
public static class RecentXg
{
    public const int Window = 5;
    public const int MinMatches = 3;

    public readonly record struct Result(double For, double Against, int Matches);

    /// <summary>
    /// Takımın son maçlarından xG ortalamasını hesaplar.
    /// </summary>
    /// <param name="teamId">Takım numarası.</param>
    /// <param name="before">Bu andan önce oynanmış maçlar sayılır (maçın başlama saati).</param>
    /// <param name="recent">Takımın son maçları (sıra önemsiz).</param>
    /// <param name="load">Maç numarasından iki takımın xG'sini getirir (alınamazsa null).</param>
    /// <returns>Ortalama; yeterli veri yoksa null.</returns>
    public static async Task<Result?> AverageAsync(int teamId, DateTimeOffset before, IReadOnlyList<TeamRecentMatch> recent,
        Func<int, Task<MatchXg?>> load)
    {
        double xgFor = 0, xgAgainst = 0;
        var count = 0;
        foreach (var m in recent.Where(r => r.FixtureId > 0 && r.Kickoff < before).OrderByDescending(r => r.Kickoff).Take(Window))
        {
            var xg = await load(m.FixtureId);
            if (xg is null)
                continue;

            var (own, other) = xg.HomeTeamId == teamId ? (xg.HomeXg, xg.AwayXg)
                : xg.AwayTeamId == teamId ? (xg.AwayXg, xg.HomeXg)
                : (null, null);
            if (own is not { } a || other is not { } b)
                continue;

            xgFor += a;
            xgAgainst += b;
            count++;
        }

        return count < MinMatches ? null : new Result(Math.Round(xgFor / count, 2), Math.Round(xgAgainst / count, 2), count);
    }
}
namespace MatchForecast.Data.Entity;

/*
 * Gece analizine her zaman alınan takımlar (admin paneli → Zamanlanmış işler → Popüler takımlar).
 * DailyForecastJob bu takımların o günkü maçlarını (hazırlık maçları hariç) lig popüler olmasa da alır; maçlar
 * DailyForecast:PopularCount kontenjanına sayılmaz.
 * - TeamId: API-Football takım numarası (anahtar; otomatik üretilmez). Admin maç listesinde takım adının yanında görür.
 * - Name: panelde gösterilen ad; eşleştirme yalnızca TeamId ile yapılır.
 * Zamanlar diğer tablolar gibi DB'de UTC, entity'de İstanbul saatidir (AppDbContext dönüştürücüsü).
 */
public sealed class PopularTeam
{
    public int TeamId { get; set; }
    public string Name { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public string? CreatedBy { get; set; }
}
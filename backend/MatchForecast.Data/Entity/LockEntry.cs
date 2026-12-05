namespace MatchForecast.Data.Entity;

/*
 * Redis'e ulaşılamadığında kullanılan yedek dağıtık kilit (DistributedLock). Anahtar Redis'teki kilit anahtarıyla aynıdır
 * (ör. "jobs:pre-match:running", "forecast:lock:123").
 * - Token: kilidi alanın rastgele değeri; bırakma yalnızca aynı token ile yapılır. Eşzamanlılık belirteci olduğu için süresi
 *   dolmuş kilidi iki örnek aynı anda devralamaz (biri DbUpdateConcurrencyException alır).
 * - ExpiresAt: bu zamandan sonra kilit boş sayılır (sahibi çökerse kalıcı kalmaz). Süresi dolan satırlar günlük
 *   temizlikte silinir (TokenCleanUpWorker).
 * Zamanlar diğer tablolar gibi DB'de UTC, entity'de İstanbul saatidir (AppDbContext dönüştürücüsü).
 */
public sealed class LockEntry
{
    public string Key { get; set; } = "";
    public string Token { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
}
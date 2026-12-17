using System.Security.Claims;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Seed;

namespace MatchForecast.Api.Services.Guest;

/*
 * Maç listesinde seçilebilecek tarihler. matches.any-date yetkisi olmayanlar (Admin örtük olarak sahip) dünün, bugünün ve yarının maçlarını görür; frontend tarih seçicisi de aynı aralıkla sınırlıdır, asıl kontrol burada (API) yapılır.
 * Geçmiş gün yalnızca geçmişe bakmak içindir: liste kayıtlı analizlerden kurulur (MatchesController.GetMatches, skorlarıyla), kayıtlı analiz açılabilir ama yeni analiz üretilmez (maç kapalıdır).
 * Misafir yalnızca bugünü görür (GuestAccess). Tahmin ucu (GET /api/matches/{id}/forecast) bu kurala tabi değildir: paylaşılan bir maç bağlantısı tarihinden bağımsız açılabilir.
 */
public static class MatchDateAccess
{
    public const int DaysAhead = 1;
    public const int DaysBack = 1;

    public static bool CanSelectAnyDate(ClaimsPrincipal user) => PermissionPolicy.HasPermission(user, PermissionKeys.MatchesAnyDate);

    // today: İstanbul'a göre bugün (çağıran TimeProvider'dan verir: clock.GetIstanbulToday()).
    public static bool IsAllowed(ClaimsPrincipal user, DateOnly date, DateOnly today)
    {
        if (GuestAccess.IsGuest(user))
            return date == today;

        return CanSelectAnyDate(user) || (date >= today.AddDays(-DaysBack) && date <= today.AddDays(DaysAhead));
    }

    // Geçmiş gün: liste kayıtlı analizlerden kurulur (API-Football listesi bitmiş maçları eler; Admin'in eski günleri de böyle görünür).
    public static bool OnlyAnalyzed(DateOnly date, DateOnly today) => date < today;
}
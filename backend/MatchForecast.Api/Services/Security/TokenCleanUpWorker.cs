using MatchForecast.Data.Configuration;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Services.Security;

/*
 * Kullanılamaz hale gelmiş token kayıtlarını günde bir siler; aksi halde tablolar sürekli büyür (misafir girişi şifresiz olduğu için her misafir girişi yeni bir refresh token satırı ekler).
 * - Refresh token: yalnızca süresi dolmuş olanlar. İptal edilmiş ama süresi dolmamış kayıtlar bilerek tutulur: tekrar kullanılırlarsa çalınma tespiti (reuse detection, bkz. AuthService.RefreshAsync) bu kayda dayanır. Süresi dolunca zaten reddedilirler, o zaman silinirler.
 * - Şifre sıfırlama: kullanılmış veya süresi dolmuş olanlar (ikisi de tekrar kullanılamaz).
 * - Süresi dolmuş bekleyen kayıtlar (pending_registrations) ve yedek kilitler (distributed_locks): CleanupTransientAsync.
 * - Süresi dolmuş SMS kodları (phone_verifications): CleanupPhoneVerificationsAsync.
 * İlk temizlik açılıştan kısa süre sonra yapılır (açılışı yavaşlatmasın). Hata olursa loglanır, bir sonraki turda tekrar denenir.
 */
public sealed class TokenCleanUpWorker(IServiceScopeFactory scopeFactory, ILogger<TokenCleanUpWorker> logger, TimeProvider clock) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, stoppingToken);
            using var timer = new PeriodicTimer(Interval);
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Uygulama kapanıyor.
        }
    }

    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            // DbContext scoped; singleton worker her turda kendi scope'unu açar.
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var (refreshTokens, resetTokens) = await CleanupAsync(db, clock.GetLocalNow().DateTime, cancellationToken);
            var (registrations, locks) = await CleanupTransientAsync(db, clock.GetLocalNow().DateTime, cancellationToken);
            var phoneCodes = await CleanupPhoneVerificationsAsync(db, clock.GetLocalNow().DateTime, cancellationToken);
            // Bilgi logu kapalıysa argümanlar (boxing, dizi) hiç hazırlanmaz (CA1873).
            if (logger.IsEnabled(LogLevel.Information))
                logger.LogInformation("Token temizliği: {RefreshTokens} refresh token, {ResetTokens} şifre sıfırlama, {Registrations} bekleyen kayıt, {Locks} kilit kaydı, {PhoneCodes} SMS kodu silindi.",
                    refreshTokens, resetTokens, registrations, locks, phoneCodes);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Hata dışarı kaçarsa BackgroundService host'u durdurur; temizlik kritik değil, yalnızca loglanır.
            logger.LogWarning(ex, "Token temizliği başarısız oldu.");
        }
    }

    // Uygulamanın geri kalanı gibi DateTime.Now (İstanbul saati) kullanılır; değerler DB'ye aynı dönüştürücüyle gider.
    public static async Task<(int RefreshTokens, int ResetTokens)> CleanupAsync(AppDbContext db, DateTime now, CancellationToken cancellationToken)
    {
        var expiredRefresh = db.RefreshTokens.Where(x => x.ExpiresAt <= now);
        var unusableReset = db.PasswordResetTokens.Where(x => x.UsedAt != null || x.ExpiresAt <= now);

        if (db.Database.IsRelational())
            return (await expiredRefresh.ExecuteDeleteAsync(cancellationToken), await unusableReset.ExecuteDeleteAsync(cancellationToken));

        // Testlerdeki bellek içi sağlayıcı ExecuteDelete desteklemez; kayıtlar yüklenip silinir.
        var refresh = await expiredRefresh.ToListAsync(cancellationToken);
        var reset = await unusableReset.ToListAsync(cancellationToken);
        db.RefreshTokens.RemoveRange(refresh);
        db.PasswordResetTokens.RemoveRange(reset);
        await db.SaveChangesAsync(cancellationToken);

        return (refresh.Count, reset.Count);
    }

    // Süresi dolmuş bekleyen kayıtlar ve yedek kilitler (ikisi de artık geçersiz; tablolar büyümesin).
    public static async Task<(int Registrations, int Locks)> CleanupTransientAsync(AppDbContext db, DateTime now, CancellationToken cancellationToken)
    {
        var registrations = db.PendingRegistrations.Where(x => x.ExpiresAt <= now);
        var locks = db.Locks.Where(x => x.ExpiresAt <= now);

        if (db.Database.IsRelational())
            return (await registrations.ExecuteDeleteAsync(cancellationToken), await locks.ExecuteDeleteAsync(cancellationToken));

        var r = await registrations.ToListAsync(cancellationToken);
        var l = await locks.ToListAsync(cancellationToken);
        db.PendingRegistrations.RemoveRange(r);
        db.Locks.RemoveRange(l);
        await db.SaveChangesAsync(cancellationToken);

        return (r.Count, l.Count);
    }

    /// <summary>
    /// Süresi dolmuş SMS doğrulama kodlarını siler.
    /// </summary>
    /// <param name="db">Veritabanı</param>
    /// <param name="now">Şu an (İstanbul saati)</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Silinen satır sayısı</returns>
    public static async Task<int> CleanupPhoneVerificationsAsync(AppDbContext db, DateTime now, CancellationToken cancellationToken)
    {
        var expired = db.PhoneVerifications.Where(x => x.ExpiresAt <= now);
        if (db.Database.IsRelational())
            return await expired.ExecuteDeleteAsync(cancellationToken);

        var rows = await expired.ToListAsync(cancellationToken);
        db.PhoneVerifications.RemoveRange(rows);
        await db.SaveChangesAsync(cancellationToken);

        return rows.Count;
    }
}
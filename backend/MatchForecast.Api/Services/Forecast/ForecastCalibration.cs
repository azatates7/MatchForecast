using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Accuracy;
using MatchForecast.Data.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Tahmin türü ve 10 puanlık güven aralığına göre geçmiş isabetten olasılık düzeltmesi (kalibrasyon).
 * Ör. "Toplam gol alt/üst" için %70–79 dediklerimiz (ortalama %74) %78 tuttuysa bu aralıktaki seçenekler yukarı çekilir.
 * - Öğrenme kalibrasyondan önceki olasılıkla yapılır (Prediction.RawConfidence; eski kayıtlarda gösterilen güven).
 * - Az örnekli aralık düzeltilmez (CalibrationMinSamples); düzeltme örnek sayısıyla büyür: fark × n / (n + CalibrationStrength). 30 örnekte ve güç 50'de farkın %37'si uygulanır, 300 örnekte %86'sı.
 * - Düzeltme en fazla CalibrationMaxShift puandır; sonuç 1–99 arasında kalır.
 * - Yalnızca seçim ve gösterilen tahmin yüzdesi düzeltilir; λ'lar, skor tablosu ve "Maç istatistikleri" tablosu model değeridir.
 */
public sealed class ForecastCalibration
{
    private readonly Dictionary<(string Market, int Bucket), (int Count, double Shift)> _shifts;

    public static readonly ForecastCalibration Empty = new(new Dictionary<(string, int), (int, double)>());

    private ForecastCalibration(Dictionary<(string, int), (int, double)> shifts) => _shifts = shifts;

    /// <summary>
    /// Düzeltme tablosundaki aralık sayısı (yönetim / test için).
    /// </summary>
    /// <returns>Düzeltme uygulanan aralık sayısı</returns>
    public int Count => _shifts.Count;

    /// <summary>
    /// Geçmiş tahminlerden düzeltme tablosunu kurar.
    /// </summary>
    /// <param name="picks">Sonucu belli seçilmiş tahminler</param>
    /// <param name="options">Kalibrasyon ayarları</param>
    /// <returns>Kalibrasyon</returns>
    public static ForecastCalibration Build(IEnumerable<AccuracyReportBuilder.SettledPick> picks, ForecastOptions options)
    {
        var shifts = new Dictionary<(string, int), (int, double)>();
        foreach (var g in picks.GroupBy(p => (p.Market, Bucket(p.RawConfidence))))
        {
            var n = g.Count();
            if (n < Math.Max(1, options.CalibrationMinSamples))
                continue;

            var gap = g.Count(p => p.Hit) * 100.0 / n - g.Average(p => p.RawConfidence);
            var shift = Math.Clamp(gap * n / (n + Math.Max(0, options.CalibrationStrength)), -options.CalibrationMaxShift, options.CalibrationMaxShift);
            shifts[g.Key] = (n, shift);
        }

        return new ForecastCalibration(shifts);
    }

    /// <summary>
    /// Olasılığı düzeltir.
    /// </summary>
    /// <param name="market">Tahmin türü</param>
    /// <param name="percent">Model olasılığı (0–100)</param>
    /// <returns>Düzeltilmiş olasılık; tabloda yoksa aynısı</returns>
    public int Apply(string market, int percent) =>
        _shifts.TryGetValue((market, Bucket(percent)), out var s) ? Math.Clamp((int)Math.Round(percent + s.Shift), 1, 99) : percent;

    private static int Bucket(int percent) => Math.Clamp(percent, 0, 99) / 10 * 10;
}

/*
 * Kalibrasyon tablosu: son CalibrationDays günün tahmin ve sonuçlarından CalibrationRefreshHours'ta bir (bellekte) yeniden kurulur. Tek sunucuda çalıştığı için dağıtık önbellek gerekmez; yeniden başlatmada ilk tahminde kurulur.
 * Hata olursa (DB) kalibrasyonsuz devam edilir (fail-open) ve bir sonraki istekte yeniden denenir.
 */
public sealed class ForecastCalibrationStore(IServiceScopeFactory scopes, IOptions<ForecastOptions> options, TimeProvider clock, ILogger<ForecastCalibrationStore> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ForecastCalibration? _current;
    private DateTimeOffset _builtAt;

    /// <summary>
    /// Geçerli kalibrasyon; kapalıysa ya da kurulamazsa boş.
    /// </summary>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Kalibrasyon</returns>
    public async Task<ForecastCalibration> GetAsync(CancellationToken cancellationToken)
    {
        var o = options.Value;
        if (!o.Calibration)
            return ForecastCalibration.Empty;

        var now = clock.GetUtcNow();
        if (_current is { } fresh && now - _builtAt < TimeSpan.FromHours(Math.Max(1, o.CalibrationRefreshHours)))
            return fresh;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_current is { } built && now - _builtAt < TimeSpan.FromHours(Math.Max(1, o.CalibrationRefreshHours)))
                return built;

            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var localNow = clock.GetLocalNow().DateTime;
            var from = localNow.AddDays(-Math.Max(1, o.CalibrationDays));
            var forecasts = await db.Forecasts.AsNoTracking()
                .Where(f => f.Kickoff >= from && f.Kickoff <= localNow)
                .Select(f => new AccuracyForecast(f.FixtureId, f.Kickoff, f.League, f.HomeTeam, f.AwayTeam, f.GeneratedAt, f.ResultJson))
                .ToListAsync(cancellationToken);
            var ids = forecasts.Select(f => f.FixtureId).ToList();
            var results = await db.MatchResults.AsNoTracking()
                .Where(r => ids.Contains(r.FixtureId))
                .ToDictionaryAsync(r => r.FixtureId, cancellationToken);

            _current = ForecastCalibration.Build(AccuracyReportBuilder.SettledPicks(forecasts, results), o);
            _builtAt = now;
            if (logger.IsEnabled(LogLevel.Information))
                logger.LogInformation("Forecast calibration rebuilt from {Forecasts} forecasts: {Buckets} buckets adjusted.", forecasts.Count, _current.Count);

            return _current;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Forecast calibration could not be built; forecasting without it.");

            return ForecastCalibration.Empty;
        }
        finally
        {
            _gate.Release();
        }
    }
}
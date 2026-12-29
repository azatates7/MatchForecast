using System.Globalization;
using Hangfire;
using Hangfire.Storage;
using MatchForecast.Api.Options;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Gece maç analizinin zamanlaması. Panelde saat ve dakika seçilir; her saat Hangfire'da ayrı bir recurring job olur ("daily-forecasts-0015", "daily-forecasts-1215", ...) ve cron'a burada çevrilir ("15 0 * * *"). Aynı iş günde birden fazla kez çalışabilir; DailyForecastJob'daki DisableConcurrentExecution çakışan çalışmaları sıraya koyar.
 * Eski/gelişmiş ayar: Times boşsa DailyForecast:Cron kullanılır (günlük tek saat değilse LegacyJobId ile aynen kaydedilir).
 */
public static class DailyForecastSchedule
{
    public const string JobIdPrefix = "daily-forecasts";
    public const string LegacyJobId = JobIdPrefix;
    public const int MaxTimes = 6;

    public static string JobId(TimeOnly time) => $"{JobIdPrefix}-{time.ToString("HHmm", CultureInfo.InvariantCulture)}";

    // Saat (İstanbul) => her gün o saatte çalışan cron ("15 0 * * *" = 00:15).
    public static string DailyCron(TimeOnly time) => $"{time.Minute} {time.Hour} * * *";

    // "dakika saat * * *" biçimindeki cron'un saati; başka biçimdeyse (ör. günde birkaç kez, haftanın bir günü) null.
    public static TimeOnly? TimeOf(string? cron)
    {
        var parts = cron?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is not { Length: 5 } || parts[2] != "*" || parts[3] != "*" || parts[4] != "*")
            return null;

        return int.TryParse(parts[0], out var minute) && int.TryParse(parts[1], out var hour)
               && minute is >= 0 and < 60 && hour is >= 0 and < 24
            ? new TimeOnly(hour, minute)
            : null;
    }

    public static bool TryParseTime(string? value, out TimeOnly time) =>
        TimeOnly.TryParseExact(value?.Trim(), new[] { "HH:mm", "H:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    // "00:15, 12:15" => sıralı, tekrarsız saat listesi; geçersiz parçalar atlanır.
    public static IReadOnlyList<TimeOnly> ParseTimes(string? csv) =>
        (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => TryParseTime(s, out var t) ? t : (TimeOnly?)null)
            .OfType<TimeOnly>()
            .Distinct()
            .Order()
            .ToList();

    public static string Format(IEnumerable<TimeOnly> times) =>
        string.Join(",", times.Order().Select(t => t.ToString("HH:mm", CultureInfo.InvariantCulture)));

    // Ayarlardan saat listesi: Times doluysa o; değilse Cron günlük tek saatse o saat; ikisi de değilse boş (legacy cron).
    public static IReadOnlyList<TimeOnly> Resolve(DailyForecastOptions options)
    {
        var times = ParseTimes(options.Times);
        if (times.Count > 0)
            return times;

        return TimeOf(options.Cron) is { } t ? [t] : [];
    }

    // Açılışta: ayarlardaki zamanlamayı Hangfire'a kaydeder. Saatler bu uygulama kapalıyken ya da işler başka sürümdeyken değiştiyse eski saatlerin kaydı silinir; yoksa iş o saatlerde de çalışırdı.
    public static void Register(IRecurringJobManager jobs, JobStorage storage, DailyForecastOptions options)
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(options.TimeZone);
        var times = Resolve(options);
        if (times.Count > 0)
            Replace(jobs, storage, times, options.TimeZone);
        else
            jobs.AddOrUpdate<DailyForecastJob>(LegacyJobId, job => job.RunAsync(false, null, CancellationToken.None),
                options.Cron, new RecurringJobOptions { TimeZone = timeZone });
    }

    // Panelden ve açılışta: listede olmayan eski job'lar (legacy dahil) silinir, yeni saatler eklenir. Hemen geçerli olur.
    public static void Replace(IRecurringJobManager jobs, JobStorage storage, IReadOnlyList<TimeOnly> times, string timeZone)
    {
        var keep = times.Select(JobId).ToHashSet();
        foreach (var job in ReadJobs(storage).Where(j => !keep.Contains(j.Id)))
            jobs.RemoveIfExists(job.Id);
        AddTimes(jobs, times, TimeZoneInfo.FindSystemTimeZoneById(timeZone));
    }

    // Kayıtlı gece analizi job'ları (bu sınıfın oluşturduğu id'ler).
    public static IReadOnlyList<RecurringJobDto> ReadJobs(JobStorage storage)
    {
        using var connection = storage.GetConnection();

        return connection.GetRecurringJobs()
            .Where(j => j.Id == LegacyJobId || j.Id.StartsWith(JobIdPrefix + "-", StringComparison.Ordinal))
            .ToList();
    }

    private static void AddTimes(IRecurringJobManager jobs, IReadOnlyList<TimeOnly> times, TimeZoneInfo timeZone)
    {
        foreach (var time in times)
        {
            // Zamanlanmış çalışma önbellektekileri atlar (force: false), başlatan yok (null = zamanlayıcı);
            // Hangfire çalışırken kendi iptal token'ını verir.
            jobs.AddOrUpdate<DailyForecastJob>(JobId(time), job => job.RunAsync(false, null, CancellationToken.None),
                DailyCron(time), new RecurringJobOptions { TimeZone = timeZone });
        }
    }
}
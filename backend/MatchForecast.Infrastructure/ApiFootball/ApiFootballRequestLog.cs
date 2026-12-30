using System.Text;
using System.Threading.Channels;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Infrastructure.ApiFootball;

/*
 * Futbol verisi istek kaydı. ApiFootballQuotaHandler ve BzzoiroRequestHandler her cevapta Record çağırır; kayıt isteği bekletmez: sınırlı bir kuyruğa atılır (dolarsa en eskisi düşer), ApiFootballRequestLogWriter birkaç saniyede bir toplu yazar. Veritabanı hatası isteği hiçbir zaman bozmaz (yalnızca loglanır). RetentionDays günden eski kayıtlar günde bir silinir.
 */
public sealed class ApiFootballRequestLog
{
    public const int RetentionDays = 30;
    private const int MaxText = 300;

    private readonly Channel<ApiFootballRequest> _queue = Channel.CreateBounded<ApiFootballRequest>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public ChannelReader<ApiFootballRequest> Reader => _queue.Reader;

    public void Record(Uri? uri, int statusCode, string? error, int durationMs, int? remaining, DateTime at) =>
        Record(ApiFootballRequest.ApiFootball, uri?.AbsolutePath.Trim('/'), uri?.Query.TrimStart('?'), statusCode, error, durationMs, remaining, at);

    public void Record(string source, string? endpoint, string? query, int statusCode, string? error, int durationMs, int? remaining, DateTime at) =>
        _queue.Writer.TryWrite(new ApiFootballRequest
        {
            Source = source,
            Endpoint = Trim(endpoint, 50) ?? "",
            Query = Trim(query, MaxText),
            StatusCode = statusCode,
            Success = statusCode is >= 200 and < 300 && error is null,
            Error = Trim(error, MaxText),
            DurationMs = durationMs,
            Remaining = remaining,
            CreatedAt = at
        });

    private static string? Trim(string? text, int max) =>
        string.IsNullOrEmpty(text) ? null : text.Length <= max ? text : text[..max];

    /*
     * Cevabın üst düzey "errors" alanı boş değilse metni (API-Football hataları 200 ile döner). Gövde tamamen ayrıştırılmaz: "errors": anahtarı aranır, değeri [] / {} değilse ilk 300 karakter alınır. Bulunamazsa null.
     */
    public static string? ErrorsOf(ReadOnlySpan<byte> body)
    {
        var at = body.IndexOf("\"errors\":"u8);
        if (at < 0)
            return null;

        var rest = body[(at + 9)..].TrimStart(" \t\r\n"u8);
        if (rest.StartsWith("[]"u8) || rest.StartsWith("{}"u8) || rest.Length == 0)
            return null;

        var end = rest.IndexOfAny("]}"u8);
        var value = end < 0 ? rest : rest[..(end + 1)];

        return Encoding.UTF8.GetString(value[..Math.Min(value.Length, MaxText)]);
    }
}

// Kuyruktaki kayıtları toplu yazar (en çok 5 sn ya da 200 kayıtta bir) ve günde bir eski kayıtları siler.
public sealed class ApiFootballRequestLogWriter(ApiFootballRequestLog log, IServiceScopeFactory scopes, ILogger<ApiFootballRequestLogWriter> logger)
    : BackgroundService
{
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(5);
    private const int BatchSize = 200;
    private DateTime _lastCleanup = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<ApiFootballRequest>(BatchSize);
        try
        {
            while (await log.Reader.WaitToReadAsync(stoppingToken))
            {
                // İlk kayıttan sonra kısa bekleme: aynı anda gelen istekler tek seferde yazılsın.
                await Task.Delay(FlushInterval, stoppingToken);
                while (batch.Count < BatchSize * 10 && log.Reader.TryRead(out var item))
                    batch.Add(item);
                await FlushAsync(batch, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            while (log.Reader.TryRead(out var item))
                batch.Add(item);
            await FlushAsync(batch, CancellationToken.None);
        }
    }

    private async Task FlushAsync(List<ApiFootballRequest> batch, CancellationToken cancellationToken)
    {
        if (batch.Count == 0)
            return;

        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.ApiFootballRequests.AddRange(batch);
            await db.SaveChangesAsync(cancellationToken);

            if (DateTime.Now - _lastCleanup > TimeSpan.FromDays(1))
            {
                _lastCleanup = DateTime.Now;
                var cutoff = DateTime.Now.AddDays(-ApiFootballRequestLog.RetentionDays);
                var old = db.ApiFootballRequests.Where(x => x.CreatedAt < cutoff);
                var deleted = db.Database.IsRelational() ? await old.ExecuteDeleteAsync(cancellationToken) : 0;
                if (deleted > 0)
                    logger.LogInformation("{Count} API-Football request logs older than {Days} days deleted.", deleted, ApiFootballRequestLog.RetentionDays);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "{Count} API-Football request logs could not be written.", batch.Count);
        }
        finally
        {
            batch.Clear();
        }
    }
}
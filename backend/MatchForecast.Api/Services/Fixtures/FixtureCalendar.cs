using System.Text.Json;
using System.Text.Json.Serialization;
using MatchForecast.Api.Options;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Fixtures;

/// <summary>
/// Popüler liglerin önümüzdeki maçları.
/// </summary>
/// <param name="UpdatedAt">Son güncelleme.</param>
/// <param name="From">İlk gün (İstanbul).</param>
/// <param name="To">Son gün (İstanbul).</param>
/// <param name="MissingDays">Son güncellemede alınamayan günler; bu günlerin maçları bir önceki dosyadan kalmadır.</param>
/// <param name="Matches">Maçlar, başlama saatine göre.</param>
public sealed record FixtureCalendar(DateTimeOffset UpdatedAt, DateOnly From, DateOnly To, IReadOnlyList<DateOnly> MissingDays, IReadOnlyList<MatchSummary> Matches);

/*
 * Fikstür dosyası (FixtureCalendar:Path). Okunan dosya bellekte tutulur, dosya değişince yeniden okunur.
 * Yazma önce geçici dosyaya yapılır, sonra yerine taşınır: yarım kalan yazma eski dosyayı bozmaz.
 * "Önbelleği Sil" bu dosyaya dokunmaz.
 */
public sealed class FixtureCalendarStore(IOptions<FixtureCalendarOptions> options, IHostEnvironment environment, ILogger<FixtureCalendarStore> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly Lock _gate = new();
    private FixtureCalendar? _calendar;
    private DateTime _writtenAt;

    public string FilePath { get; } = Path.GetFullPath(options.Value.Path, environment.ContentRootPath);

    /// <summary>
    /// Kayıtlı fikstür.
    /// </summary>
    /// <returns>Fikstür; dosya yoksa ya da okunamıyorsa null.</returns>
    public FixtureCalendar? Read()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(FilePath))
                    return null;

                var writtenAt = File.GetLastWriteTimeUtc(FilePath);
                if (_calendar is null || writtenAt != _writtenAt)
                {
                    _calendar = JsonSerializer.Deserialize<FixtureCalendar>(File.ReadAllText(FilePath), Json);
                    _writtenAt = writtenAt;
                }

                return _calendar;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                logger.LogWarning(ex, "Fixture calendar {Path} could not be read.", FilePath);

                return null;
            }
        }
    }

    public void Write(FixtureCalendar calendar)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(calendar, Json));
            File.Move(temporary, FilePath, overwrite: true);
            _calendar = null;
        }
    }
}

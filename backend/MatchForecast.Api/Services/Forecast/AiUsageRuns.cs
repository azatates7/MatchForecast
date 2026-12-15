using MatchForecast.Common.Extensions;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

// "ai_usages" satırından raporun ihtiyaç duyduğu alanlar (CreatedAt İstanbul saatidir ve çağrının BİTTİĞİ anı gösterir).
public sealed record AiUsageRunRow(
    DateTime CreatedAt,
    int FixtureId,
    string Purpose,
    string Provider,
    string Model,
    bool Success,
    int? InputTokens,
    int? OutputTokens,
    int SearchQueries,
    int DurationMs,
    decimal EstimatedCostUsd);

/*
 * AI çağrılarını zaman aralığı olan "çalışmalara" toplar (AI kullanımı sekmesindeki liste).
 *   - Aynı tür + sağlayıcı + modeldeki çağrılar zamana göre dizilir; bir çağrı, öncekinin bitişinden en çok maxGap sonra başlıyorsa aynı çalışmaya girer.
 *   - Tek çağrılık çalışma "tekil" (ör. kullanıcının açtığı maç), birden çok çağrılık "toplu" (gece analizi, ön ısıtma, yenileme) sayılır.
 *   - Toplu iş araya giren uzun bir beklemeyle (kota, yeniden deneme) birkaç çalışmaya bölünebilir; her parça kendi aralığıyla görünür.
 *   - Çağrının başlangıcı = kayıt anı − süre. Paralel çağrılarda sonraki çağrı öncekinin bitişinden önce başlar; fark negatif olduğu için aynı çalışmada kalır.
 * Çıktı en yeni çalışma önce sıralıdır ve en çok limit satırdır (toplamlar bu listeden değil, tüm satırlardan hesaplanır).
 */
public static class AiUsageRuns
{
    public static IReadOnlyList<AiUsageRunResponse> Build(IEnumerable<AiUsageRunRow> rows, TimeSpan maxGap, int limit)
    {
        var runs = new List<Run>();

        foreach (var group in rows.GroupBy(x => (x.Purpose, x.Provider, x.Model)))
        {
            Run? current = null;

            foreach (var row in group.OrderBy(x => x.CreatedAt))
            {
                var start = row.CreatedAt - TimeSpan.FromMilliseconds(row.DurationMs);

                if (current is not null && start - current.End <= maxGap)
                {
                    current.Add(row, start);
                    continue;
                }

                current = new Run(row, start);
                runs.Add(current);
            }
        }

        return runs
            .OrderByDescending(x => x.End).ThenBy(x => x.Purpose, StringComparer.Ordinal).ThenBy(x => x.Model, StringComparer.Ordinal)
            .Take(Math.Max(0, limit))
            .Select(x => x.ToResponse())
            .ToList();
    }

    private static DateTimeOffset Istanbul(DateTime local) =>
        new(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), IstanbulTime.Zone.GetUtcOffset(local));

    private sealed class Run
    {
        private readonly HashSet<int> _fixtures = [];
        private int _failures;
        private long _inputTokens;
        private long _outputTokens;
        private int _searchQueries;
        private decimal _cost;

        public Run(AiUsageRunRow first, DateTime start)
        {
            Purpose = first.Purpose;
            Provider = first.Provider;
            Model = first.Model;
            Start = start;
            End = first.CreatedAt;
            Add(first, start);
        }

        public string Purpose { get; }
        public string Provider { get; }
        public string Model { get; }
        public DateTime Start { get; private set; }
        public DateTime End { get; private set; }
        public int Calls { get; private set; }

        public void Add(AiUsageRunRow row, DateTime start)
        {
            Calls++;
            if (!row.Success)
                _failures++;

            _fixtures.Add(row.FixtureId);
            _inputTokens += row.InputTokens ?? 0;
            _outputTokens += row.OutputTokens ?? 0;
            _searchQueries += row.SearchQueries;
            _cost += row.EstimatedCostUsd;

            if (start < Start)
                Start = start;
            
            if (row.CreatedAt > End)
                End = row.CreatedAt;
        }

        public AiUsageRunResponse ToResponse() => new(
            Istanbul(Start), Istanbul(End), Purpose, Provider, Model, Calls, _failures, _fixtures.Count,
            _inputTokens, _outputTokens, _searchQueries, _cost, (int)Math.Min((End - Start).TotalMilliseconds, int.MaxValue));
    }
}
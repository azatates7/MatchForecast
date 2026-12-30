using System.Diagnostics;
using System.Text.RegularExpressions;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Infrastructure.FootballSource;

/*
 * Bzzoiro'ya giden her denemeyi istek kaydına yazar (ApiFootballRequestLog); yönetim panelinde API-Football kaydının yanında gösterilir.
 * Yoldaki numara sorguya taşınır ("events/123/odds" => "events/{id}/odds", "id=123"); böylece uç nokta özeti maç maç bölünmez. Anahtar başlıkta gittiği için kayda girmez.
 */
public sealed partial class BzzoiroRequestHandler(ApiFootballRequestLog requestLog, TimeProvider clock) : DelegatingHandler
{
    private const string ApiPrefix = "/api/v2/";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            var status = (int)response.StatusCode;
            Record(request.RequestUri, status, response.IsSuccessStatusCode ? null : $"HTTP {status}", started, BzzoiroClient.RemainingOf(response));

            return response;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Bağlantı hatası / zaman aşımı da kayda girer (durum 0).
            Record(request.RequestUri, 0, ex.Message, started, null);
            throw;
        }
    }

    private void Record(Uri? uri, int status, string? error, long started, int? remaining)
    {
        var path = uri?.AbsolutePath ?? "";
        path = (path.StartsWith(ApiPrefix, StringComparison.Ordinal) ? path[ApiPrefix.Length..] : path).Trim('/');
        var id = IdSegment().Match(path);
        var query = uri?.Query.TrimStart('?') ?? "";
        if (id.Success)
        {
            path = IdSegment().Replace(path, "{id}");
            query = query.Length == 0 ? $"id={id.Value}" : $"id={id.Value}&{query}";
        }

        requestLog.Record(ApiFootballRequest.Bzzoiro, path, query, status, error, (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds, remaining, clock.GetLocalNow().DateTime);
    }

    [GeneratedRegex(@"(?<=/)\d+(?=/|$)")]
    private static partial Regex IdSegment();
}

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatchForecast.Data.Entity;
using Microsoft.AspNetCore.WebUtilities;

namespace MatchForecast.Infrastructure.FootballSource;

/*
 * API-Football istemcilerinin önünde durur ve isteği seçili kaynağa gönderir (FootballSources). Cevap her zaman API-Football biçimindedir; çağıran kod hangi kaynağın kullanıldığını bilmez.
 * - Bzzoiro seçiliyse BzzoiroFootball karşılar. Hata, dolmuş kota ya da eşleşmeyen maçta aynı istek API-Football'a gider; o da veremezse hata döner.
 * - Bzzoiro'da olmayan seçili takım maçları (GapMatches) kayıttan karşılanır; bu maçlar için kullanıcı isteği API-Football'a gitmez.
 * - API-Football seçiliyse istek olduğu gibi geçer. Bzzoiro döneminde kendi numarasıyla kaydedilmiş maç varsa numaralar iki yönde çevrilir; geri dönünce o tahminler de çalışmaya devam eder.
 */
public sealed class FootballSourceHandler(FootballSources sources, BzzoiroFootball bzzoiro, FootballLinks links, GapMatches gaps, ILogger<FootballSourceHandler> logger) : DelegatingHandler
{
    private const string EmptyResponse = """{"errors":[],"results":0,"response":[]}""";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var route = request.RequestUri!.AbsolutePath.Trim('/');
        var query = Query(request.RequestUri);
        var added = new List<GapMatch>();
        if (sources.Of(FootballDataGroup.Matches) == FootballSourceName.Bzzoiro)
        {
            await gaps.EnsureLoadedAsync();
            if (query.TryGetValue("fixture", out var fixture) && int.TryParse(fixture, out var fixtureId) && gaps.Answer(route, fixtureId) is { } known)
                return Ok(known);

            added = TakeAdded(route, query);
            if (added.Count > 0 && !query.ContainsKey("date") && !query.ContainsKey("ids"))
                return Ok(new JsonArray(added.Select(m => (JsonNode?)GapMatches.Item(m)).ToArray()));
        }

        if (sources.Of(GroupOf(route)) == FootballSourceName.ApiFootball)
            return await SendApiFootballAsync(request, route, cancellationToken);

        string? failure = null;
        try
        {
            if (await bzzoiro.TryAsync(route, query, (path, token) => ReadAsync(request, path, token), cancellationToken) is { } response)
            {
                Append(response, added);

                return Ok(response);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            failure = ex is BzzoiroException ? ex.Message : "Bzzoiro response could not be processed.";
            logger.LogWarning(ex, "Bzzoiro could not answer {Route}; API-Football is used.", route);
        }

        if (failure is null && gaps.IsRelated(query))
            return await SendRelatedAsync(request, route, cancellationToken);

        var fallback = await SendApiFootballAsync(request, route, cancellationToken);
        if (failure is null || await IsUsableAsync(fallback, cancellationToken))
            return fallback;

        fallback.Dispose();

        return Json(new JsonObject { ["errors"] = new JsonObject { ["bzzoiro"] = failure }, ["results"] = 0, ["response"] = new JsonArray() });
    }

    // Sorulan eklenmiş maçlar; "ids" sorgusundan çıkarılır, tek maç sorgusunda ve yalnızca bu maçlar soruluyorsa sorgudan geriye bir şey kalmaz.
    private List<GapMatch> TakeAdded(string route, Dictionary<string, string> query)
    {
        if (route != "fixtures")
            return [];

        if (query.TryGetValue("date", out var date))
            return DateOnly.TryParse(date, System.Globalization.CultureInfo.InvariantCulture, out var day) ? gaps.Day(day)?.Matches.ToList() ?? [] : [];

        var name = query.ContainsKey("ids") ? "ids" : "id";
        if (!query.TryGetValue(name, out var text))
            return [];

        var parts = text.Split('-');
        var found = parts.Select(p => int.TryParse(p, out var id) ? gaps.Find(id) : null).OfType<GapMatch>().DistinctBy(m => m.Id).ToList();
        var rest = parts.Where(p => found.All(m => m.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) != p)).ToList();
        if (found.Count == 0)
            return found;

        if (rest.Count == 0)
            query.Remove(name);
        else
            query[name] = string.Join('-', rest);

        return found;
    }

    // Bzzoiro aynı maçı da verdiyse onunki kalır.
    private static void Append(JsonArray response, List<GapMatch> added)
    {
        if (added.Count == 0)
            return;

        var present = response.OfType<JsonObject>().Select(BzzoiroFootball.ApiFixture).OfType<SourceFixture>().ToList();
        foreach (var item in added.Select(GapMatches.Item))
            if (BzzoiroFootball.ApiFixture(item) is { } match && present.All(p => p.Id != match.Id) && FixtureMatcher.Match(present, [match]).Count == 0)
                response.Add((JsonNode)item);
    }

    private async Task<HttpResponseMessage> SendRelatedAsync(HttpRequestMessage request, string route, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.PathAndQuery;
        if (await gaps.FallbackAsync(path) is { } stored)
            return Json(JsonNode.Parse(stored)!.AsObject());

        var response = await SendApiFootballAsync(request, route, cancellationToken);
        if (await IsUsableAsync(response, cancellationToken))
            await gaps.SaveFallbackAsync(path, await response.Content.ReadAsStringAsync(cancellationToken));

        return response;
    }

    private static HttpResponseMessage Ok(JsonArray response) =>
        Json(new JsonObject { ["errors"] = new JsonArray(), ["results"] = response.Count, ["paging"] = new JsonObject { ["current"] = 1, ["total"] = 1 }, ["response"] = response });

    public static FootballDataGroup GroupOf(string route) => route switch
    {
        "odds" => FootballDataGroup.Odds,
        "fixtures/lineups" or "fixtures/players" or "fixtures/events" or "players" or "players/squads" or "injuries" or "coachs" => FootballDataGroup.Players,
        _ => FootballDataGroup.Matches
    };

    private static Dictionary<string, string> Query(Uri uri) => QueryHelpers.ParseQuery(uri.Query).ToDictionary(x => x.Key, x => x.Value.ToString());

    // Numara eşlemesi için okuma: hata isteği bozmaz, null döner.
    private async Task<JsonObject?> ReadAsync(HttpRequestMessage source, string path, CancellationToken cancellationToken)
    {
        try
        {
            using var request = Copy(source, new Uri(source.RequestUri!, "/" + path));
            using var response = await base.SendAsync(request, cancellationToken);
            if (!await IsUsableAsync(response, cancellationToken))
                return null;

            return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken)) as JsonObject;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "API-Football could not be read for fixture matching.");

            return null;
        }
    }

    private static HttpRequestMessage Copy(HttpRequestMessage source, Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        foreach (var (name, values) in source.Headers)
            request.Headers.TryAddWithoutValidation(name, values);

        return request;
    }

    // API-Football hataları 200 ile "errors" alanında döner.
    private static async Task<bool> IsUsableAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
            return false;

        await response.Content.LoadIntoBufferAsync(cancellationToken);
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));

            return !doc.RootElement.TryGetProperty("errors", out var errors) || errors.ValueKind switch
            {
                JsonValueKind.Object => !errors.EnumerateObject().Any(),
                JsonValueKind.Array => errors.GetArrayLength() == 0,
                _ => true
            };
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<HttpResponseMessage> SendApiFootballAsync(HttpRequestMessage request, string route, CancellationToken cancellationToken)
    {
        await links.LoadAsync(cancellationToken);
        if (!links.HasBornFixtures)
            return await base.SendAsync(request, cancellationToken);

        var query = Query(request.RequestUri!);
        await LinkBornAsync(request, query, cancellationToken);
        if (Translate(query) is not { } translated)
            return Json(JsonNode.Parse(EmptyResponse)!.AsObject());

        using var copy = Copy(request, new Uri(QueryHelpers.AddQueryString(new Uri(request.RequestUri!, "/" + route).ToString(), translated!)));
        var response = await base.SendAsync(copy, cancellationToken);
        if (route is not ("fixtures" or "fixtures/headtohead") || !await IsUsableAsync(response, cancellationToken))
            return response;

        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))!.AsObject();
        foreach (var fixture in (body["response"] as JsonArray ?? []).Select(i => i?["fixture"]).OfType<JsonObject>())
            if (fixture["id"] is JsonValue v && v.TryGetValue(out int id) && links.ByApiFootball(FootballLinkKind.Fixture, id) is { } link)
                fixture["id"] = link.CanonicalId;

        response.Content = new StringContent(body.ToJsonString(), new MediaTypeHeaderValue("application/json"));

        return response;
    }

    // Sorgudaki uygulama numaraları => API-Football numaraları; karşılığı olmayan tek kayıt soruluyorsa null.
    private Dictionary<string, string?>? Translate(Dictionary<string, string> query)
    {
        var result = new Dictionary<string, string?>();
        foreach (var (name, value) in query)
        {
            FootballLinkKind? kind = name switch
            {
                "id" or "ids" or "fixture" => FootballLinkKind.Fixture,
                "team" or "h2h" => FootballLinkKind.Team,
                "league" => FootballLinkKind.League,
                _ => null
            };
            if (kind is not { } k)
            {
                result[name] = value;
                continue;
            }

            var parts = value.Split('-');
            var ids = parts.Select(p => int.TryParse(p, out var id) ? ApiFootballId(k, id) : null).OfType<int>().ToList();
            if (ids.Count == 0 || name != "ids" && ids.Count < parts.Length)
                return null;

            result[name] = string.Join('-', ids);
        }

        return result;
    }

    private int? ApiFootballId(FootballLinkKind kind, int id)
    {
        if (!FootballIds.IsBzzoiro(id))
            return id;

        return (kind == FootballLinkKind.Fixture ? links.ByCanonical(kind, id) : links.ByBzzoiro(kind, id - FootballIds.Offset))?.ApiFootballId;
    }

    private static readonly SemaphoreSlim BornGate = new(1, 1);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<DateOnly, DateTimeOffset> BornChecked = new();

    /*
     * Bzzoiro döneminde kendi numarasını almış maçların API-Football karşılığını, sorulan gün ya da maç için arar. Gün başına saatte en çok bir istek.
     */
    private async Task LinkBornAsync(HttpRequestMessage request, Dictionary<string, string> query, CancellationToken cancellationToken)
    {
        var days = new HashSet<DateOnly>();
        if (query.TryGetValue("date", out var text) && DateOnly.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var date))
            days.Add(date);

        foreach (var value in (query.GetValueOrDefault("fixture") ?? query.GetValueOrDefault("id") ?? query.GetValueOrDefault("ids") ?? "").Split('-'))
            if (int.TryParse(value, out var id) && links.ByCanonical(FootballLinkKind.Fixture, id) is { ApiFootballId: null, Kickoff: { } kickoff })
                days.Add(DateOnly.FromDateTime(kickoff));

        foreach (var day in days)
        {
            var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(3));
            if (links.UnlinkedFixtures(start, start.AddDays(1)).Count == 0)
                continue;

            await BornGate.WaitAsync(cancellationToken);
            try
            {
                var born = links.UnlinkedFixtures(start, start.AddDays(1));
                if (born.Count == 0 || BornChecked.TryGetValue(day, out var checkedAt) && DateTimeOffset.UtcNow - checkedAt < TimeSpan.FromHours(1))
                    continue;

                BornChecked[day] = DateTimeOffset.UtcNow;
                var items = (await ReadAsync(request, $"fixtures?date={day:yyyy-MM-dd}&timezone=Europe%2FIstanbul", cancellationToken))?["response"] as JsonArray ?? [];
                var candidates = items.OfType<JsonObject>().Select(BzzoiroFootball.ApiFixture).OfType<SourceFixture>()
                    .Where(c => links.ByApiFootball(FootballLinkKind.Fixture, c.Id) is null).ToList();
                var pairs = FixtureMatcher.Match(born.Select(b => new SourceFixture(b.BzzoiroId, new DateTimeOffset(b.Kickoff!.Value, TimeSpan.FromHours(3)), null, b.Name, null, b.AwayName ?? "")).ToList(), candidates);
                await links.SaveAsync(pairs.Select(p =>
                {
                    var row = born.First(b => b.BzzoiroId == p.Left.Id);

                    return new FootballLink { Kind = row.Kind, BzzoiroId = row.BzzoiroId, ApiFootballId = p.Right.Id, CanonicalId = row.CanonicalId, Name = row.Name, AwayName = row.AwayName, Kickoff = row.Kickoff, CreatedAt = row.CreatedAt };
                }).ToList(), cancellationToken);
            }
            finally
            {
                BornGate.Release();
            }
        }
    }

    private static HttpResponseMessage Json(JsonObject body) => new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), new MediaTypeHeaderValue("application/json")) };
}

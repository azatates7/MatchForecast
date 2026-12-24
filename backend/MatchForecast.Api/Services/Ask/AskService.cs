using System.Diagnostics;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Fixtures;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.AI;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Common;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Ask;

/*
 * "Bana Sor": soruyu projenin kendi kayıtlarıyla cevaplar (RAG: önce kayıt bulunur, sonra model yalnızca o kayıtla cevap yazar).
 * 1. Sorulan maç bulunur (AI'sız): "bu maç" => ekranda açık maç; takım adı => dünün, bugünün ve yarının maçları, orada yoksa geçmiş tahminler; "bugün" gibi genel soru => günün maçları.
 *    Yakın günlerde maçı olmayan takımın ya da "ne zaman / fikstür" sorusunun maçı haftalık fikstür dosyasından gelir (FixtureCalendarStore; bugün ve yarın her zaman güncel listeden okunur).
 * 2. Maçın tahmini önce önbellekten (Redis), yoksa veritabanından okunur.
 * 3. Tahmini olmayan maçta yalnızca tarih ve saat verilir: analiz maç günü hazır olur. Soru geçmişle ilgiliyse aynı takımların son maçları (tahmin + sonuç) eklenir.
 * 4. Hiç kayıt yoksa AI çağrılmaz, hazır cevap döner. Selam, hâl hatır ve teşekküre de hazır cevap verilir (SmallTalk).
 *
 * Vektör veritabanı yok: kayıtlar yapılandırılmış (maç, takım, tarih) ve gün içinde değişiyor; ada ve tarihe göre arama kesin sonuç verir.
 * Sohbet yeni tahmin üretmez. Erişim kuralları tahmin ekranıyla aynıdır: misafir yalnızca bugünün izinli maçları (kapanınca tahminsiz), günlük maç hakkı önbellekte olmayan açık maçta düşer.
 */
public sealed class AskService(
    AppDbContext db,
    IRedisCacheService cache,
    IOddsProvider odds,
    FixtureCalendarStore calendar,
    ForecastService forecasts,
    ForecastDailyLimit dailyLimit,
    IForecastAiClient ai,
    IAiUsageStore usage,
    IOptions<AskOptions> options,
    ILogger<AskService> logger,
    TimeProvider clock)
{
    private const int MaxMatches = 3;
    private const int MaxDayMatches = 15;
    private const int MaxFixtures = 5;
    private const int MaxSimilar = 6;
    private const int MaxSources = 5;
    private const int HistoryDays = 120;
    private const int HistoryScan = 3000;

    // Aksansız, küçük harfli sözcük başları (TeamMentions.Tokens).
    private static readonly string[] DayWords = ["bugun", "yarin", "gunun", "today", "tonight", "tomorrow"];
    private static readonly string[] TomorrowWords = ["yarin", "tomorrow"];
    private static readonly string[] PastWords = ["gecmis", "gecen", "onceki", "son", "daha", "history", "past", "last", "previous", "recent", "zuletzt", "letzte"];
    // Sıradaki maç soruluyor ("ne zaman", "sonraki maçı"); ProgramWords birden fazla maç ister ("fikstürü").
    private static readonly string[] NextWords = ["zaman", "sonraki", "siradaki", "gelecek", "onumuzdeki", "upcoming", "next", "when", "wann", "nachste"];
    private static readonly string[] ProgramWords = ["fikstur", "takvim", "programi", "maclari", "fixture", "schedule", "matches", "spielplan", "spiele"];

    // Sorunun eşleştirildiği maç; Match yalnızca güncel listeden geldiyse dolu (kayıtlı tahminden gelen bitmiş / geçmiş maçta null).
    private sealed record Candidate(int Id, string Home, string Away, DateTimeOffset Kickoff, MatchSummary? Match);

    // Modele verilecek metin ve dayandığı kayıtlar.
    private sealed record Context(string Text, List<AskSource> Sources, int FixtureId);

    /// <summary>
    /// Soruyu cevaplar.
    /// </summary>
    /// <param name="request">Soru ve ekranda açık maç.</param>
    /// <param name="user">Soran kullanıcı (erişim kuralları için).</param>
    /// <param name="guestLeague">Misafirin görebileceği lig (bağlandığı ülkeye göre).</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Cevap ve kullanılan kayıtlar.</returns>
    public async Task<AskResponse> AskAsync(AskRequest request, ClaimsPrincipal user, GuestLeague guestLeague, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
            throw new ForecastException(Lang.T("Yapay zeka sohbeti şu an kapalı.", "The AI chat is currently turned off.", "Der KI-Chat ist derzeit ausgeschaltet."), StatusCodes.Status503ServiceUnavailable);

        if (SmallTalk.Reply(request.Question) is { } reply)
            return new AskResponse(reply, []);

        var context = await RetrieveAsync(request, user, guestLeague, cancellationToken);
        if (context is null)
            return new AskResponse(Lang.T(
                "Bu soruyla ilgili bir maç kaydı bulamadım. Takım adını yazarak (ör. \"Galatasaray maçı ne olur ?\") ya da bir maçı açıp \"Bu maç ne olur ?\" diye sorabilirsin.",
                "I could not find a match record for this question. Try naming a team (e.g. \"What about the Galatasaray match?\") or open a match and ask \"What will happen in this match?\".",
                "Zu dieser Frage habe ich kein Spiel gefunden. Nenne ein Team (z. B. \"Wie geht das Bayern-Spiel aus?\") oder öffne ein Spiel und frage \"Wie geht dieses Spiel aus?\"."), []);

        var prompt = AskPrompt.BuildUser(request.Question, context.Text, clock.GetUtcNow());
        // Anahtar prompt'un tamamından: tahmin, kadro ya da skor değişince eski cevap kullanılmaz.
        var key = CacheKeys.AskAnswer(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(prompt)))[..32]);
        if (await cache.GetAsync<string>(key) is { Length: > 0 } cached)
            return new AskResponse(cached, context.Sources);

        await EnsureWithinDailyLimitAsync(cancellationToken);
        var answer = await CompleteAsync(prompt, context.FixtureId, cancellationToken);
        await cache.SetAsync(key, answer, TimeSpan.FromMinutes(options.Value.CacheMinutes));

        return new AskResponse(answer, context.Sources);
    }

    private async Task<Context?> RetrieveAsync(AskRequest request, ClaimsPrincipal user, GuestLeague guestLeague, CancellationToken cancellationToken)
    {
        var words = TeamMentions.Tokens(request.Question);
        var guest = GuestAccess.IsGuest(user);

        // "Bu maç ne olur ?": soruda başka takım adına benzeyen sözcük olsa da açık maç kastedilir.
        if (request.FixtureId is { } open && AsksThisMatch(words) && await OpenMatchAsync(open, user, guestLeague, cancellationToken) is { } thisMatch)
            return await MatchesContextAsync([thisMatch], words, user, cancellationToken, SelectedTeam(request, thisMatch));

        var current = await CurrentCandidatesAsync(guest, guestLeague, cancellationToken);
        var upcoming = guest ? [] : Upcoming();

        // Açık maçta takım seçildiyse soru o takım içindir; soruda maçın dışından bir takım adı geçiyorsa seçim yok sayılır.
        var selected = request is { Team: not null, FixtureId: { } fixtureId } ? await OpenMatchAsync(fixtureId, user, guestLeague, cancellationToken) : null;
        if (selected is not null && TopScore(words, [.. current.Concat(upcoming).Where(c => !SharesTeam(c, selected))]) >= 1)
            selected = null;

        var team = selected is null ? null : SelectedTeam(request, selected);
        var asked = team is null ? words : [.. words, .. TeamMentions.Tokens(team)];
        var program = Has(words, ProgramWords);
        if (!guest && (program || Has(words, NextWords)) && !Has(words, PastWords))
        {
            var now = clock.GetUtcNow();
            var next = Best(asked, [.. current.Where(c => c.Kickoff > now), .. upcoming], program ? MaxFixtures : 1);
            if (next.Count > 0)
                return await MatchesContextAsync(next, words, user, cancellationToken);
        }

        if (selected is not null)
            return await MatchesContextAsync([selected], words, user, cancellationToken, team);

        var mentioned = Best(words, current);
        // İki takımı da yazılan ileri tarihli maç, yakın günlerde yalnızca biri oynayan maçtan önce gelir.
        if (!Has(words, PastWords) && TopScore(words, upcoming) > TopScore(words, current))
            mentioned = Best(words, upcoming, 1);

        if (mentioned.Count > 0)
            return await MatchesContextAsync(mentioned, words, user, cancellationToken);

        // Yakın günlerde maçı olmayan takım: geçmiş kayıtları. Misafire geçmiş maç gösterilmez.
        if (!guest && await HistoryContextAsync(words, cancellationToken) is { } history)
            return history;

        if (!Has(words, DayWords) && request.FixtureId is { } id && await OpenMatchAsync(id, user, guestLeague, cancellationToken) is { } opened)
            return await MatchesContextAsync([opened], words, user, cancellationToken);

        return await DayContextAsync(current, Has(words, TomorrowWords) ? 1 : 0, guest, cancellationToken);
    }

    private static string? SelectedTeam(AskRequest request, Candidate match) => request.Team switch
    {
        "home" => match.Home,
        "away" => match.Away,
        _ => null
    };

    private static bool SharesTeam(Candidate a, Candidate b) =>
        a.Home == b.Home || a.Home == b.Away || a.Away == b.Home || a.Away == b.Away;

    private static bool AsksThisMatch(IReadOnlyList<string> words)
    {
        for (var i = 0; i + 1 < words.Count; i++)
        {
            if (words[i] is "bu" or "this" && (words[i + 1].StartsWith("mac", StringComparison.Ordinal) || words[i + 1] is "match" or "game"))
                return true;
        }

        return false;
    }

    private static bool Has(IReadOnlyList<string> words, string[] starts) =>
        words.Any(w => starts.Any(s => s.Length <= 4 ? w == s : w.StartsWith(s, StringComparison.Ordinal)));

    // Soruda en çok geçen maçlar: iki takımı da yazılan maç, tek takımı yazılana göre önce gelir.
    private List<Candidate> Best(IReadOnlyList<string> words, IReadOnlyList<Candidate> candidates, int count = MaxMatches)
    {
        var now = clock.GetUtcNow();
        var scored = candidates
            .Select(c => (Candidate: c, Score: TeamMentions.Score(words, c.Home, c.Away)))
            .Where(x => x.Score >= 1)
            .ToList();
        if (scored.Count == 0)
            return [];

        var top = scored.Max(x => x.Score);

        return scored.Where(x => x.Score == top)
            .Select(x => x.Candidate)
            .OrderBy(c => (c.Kickoff - now).Duration())
            .Take(count)
            .ToList();
    }

    // Takım adı geçmeyen (1'in altındaki) eşleşme sayılmaz.
    private static double TopScore(IReadOnlyList<string> words, IReadOnlyList<Candidate> candidates) =>
        candidates.Select(c => TeamMentions.Score(words, c.Home, c.Away)).Where(s => s >= 1).DefaultIfEmpty().Max();

    // Fikstür dosyasındaki yarından sonraki maçlar. Dosyada bugüne ya da yarına kalmış maç alınmaz: güncel listede yoksa ertelenmiştir.
    private List<Candidate> Upcoming()
    {
        var tomorrow = clock.GetIstanbulToday().AddDays(1);

        return (calendar.Read()?.Matches ?? []).Where(m => IstanbulTime.LocalDate(m.Kickoff) > tomorrow).Select(ToCandidate).ToList();
    }

    private async Task<Candidate?> OpenMatchAsync(int fixtureId, ClaimsPrincipal user, GuestLeague guestLeague, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(fixtureId, cancellationToken);
        if (match is null)
            return null;

        var allowed = GuestAccess.IsGuest(user)
            ? GuestAccess.IsAllowedToday(match, guestLeague)
            : MatchDateAccess.IsAllowed(user, IstanbulTime.LocalDate(match.Kickoff), clock.GetIstanbulToday());

        return allowed ? ToCandidate(match) : null;
    }

    /*
     * Dünün, bugünün ve yarının maçları (misafirde yalnızca bugünün izinli ligi).
     * Maç listesi bitmiş maçları içermez; onlar kayıtlı tahminlerden eklenir. Liste alınamazsa kayıtlı tahminlerle devam edilir.
     */
    private async Task<IReadOnlyList<Candidate>> CurrentCandidatesAsync(bool guest, GuestLeague guestLeague, CancellationToken cancellationToken)
    {
        var today = clock.GetIstanbulToday();
        var list = new List<Candidate>();
        try
        {
            var matches = guest
                ? GuestAccess.Filter(await odds.GetMatchesAsync(today, cancellationToken), guestLeague)
                : [.. await MatchDay.WithCarryOverAsync(odds, today, cancellationToken, clock.GetIstanbulNow()), .. await odds.GetMatchesAsync(today.AddDays(1), cancellationToken)];
            list.AddRange(matches.DistinctBy(m => m.Id).Select(ToCandidate));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Match list for the AI chat could not be loaded; continuing with saved forecasts.");
        }

        var from = today.AddDays(guest ? 0 : -MatchDateAccess.DaysBack).ToDateTime(TimeOnly.MinValue);
        var to = today.AddDays(guest ? 1 : MatchDateAccess.DaysAhead + 1).ToDateTime(TimeOnly.MinValue);
        var saved = db.Forecasts.AsNoTracking().Where(f => f.Kickoff >= from && f.Kickoff < to);
        if (guest)
        {
            var (country, league) = guestLeague;
            saved = saved.Where(f => f.Country == country && f.League == league);
        }

        var known = list.Select(c => c.Id).ToHashSet();
        list.AddRange((await CandidatesAsync(saved, cancellationToken)).Where(c => !known.Contains(c.Id)));

        return list;
    }

    private static Candidate ToCandidate(MatchSummary m) => new(m.Id, m.HomeTeam, m.AwayTeam, m.Kickoff, m);

    private static async Task<List<Candidate>> CandidatesAsync(IQueryable<ForecastRecord> query, CancellationToken cancellationToken) =>
        (await query.OrderByDescending(f => f.Kickoff)
            .Take(HistoryScan)
            .Select(f => new { f.FixtureId, f.HomeTeam, f.AwayTeam, f.Kickoff })
            .ToListAsync(cancellationToken))
        .Select(f => new Candidate(f.FixtureId, TeamNames.Fix(f.HomeTeam), TeamNames.Fix(f.AwayTeam), IstanbulTime.FromLocal(f.Kickoff), null))
        .ToList();

    private async Task<Context> MatchesContextAsync(IReadOnlyList<Candidate> matches, IReadOnlyList<string> words, ClaimsPrincipal user,
        CancellationToken cancellationToken, string? team = null)
    {
        var text = new StringBuilder();
        if (team is not null)
            text.AppendLine($"SORULAN TAKIM: {team}");

        var sources = new List<AskSource>();
        foreach (var candidate in matches)
        {
            var (forecast, kind) = await ForecastAsync(candidate, user, cancellationToken);
            sources.Add(new AskSource(kind, candidate.Id, Name(candidate)));
            text.AppendLine(forecast is not null
                ? AskPrompt.Describe(forecast, clock.GetUtcNow())
                : candidate.Match is { } match ? AskPrompt.DescribeWithoutForecast(match, clock.GetUtcNow()) : $"MAÇ: {Name(candidate)}. Tahmini yok.");

            if (GuestAccess.IsGuest(user) || !Has(words, PastWords))
                continue;

            var past = await PastOfTeamsAsync(team is null ? [candidate.Home, candidate.Away] : [team], candidate.Id, candidate.Kickoff, cancellationToken);
            text.Append(past.Text);
            sources.AddRange(past.Sources);
        }

        return new Context(text.ToString(), sources.Take(MaxSources).ToList(), matches[0].Id);
    }

    /*
     * Maçın tahmini: önce önbellek, yoksa veritabanı.
     * Önbellekte olmayan açık maç günlük haktan düşer (tahmin ekranıyla aynı kural); hak yoksa 429.
     */
    private async Task<(ForecastResult? Forecast, string Kind)> ForecastAsync(Candidate candidate, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var closed = candidate.Match is null || ForecastService.ClosedReason(candidate.Match, clock.GetLocalNow()) is not null;
        if (closed && GuestAccess.IsGuest(user))
            return (null, AskSource.Fixture);

        var kind = AskSource.Cache;
        var forecast = await cache.GetAsync<ForecastResult>(CacheKeys.Forecast(candidate.Id));
        if (forecast is null)
        {
            kind = AskSource.Database;
            forecast = await forecasts.GetStoredForecastAsync(candidate.Id, cancellationToken);
            if (forecast is null)
                return (null, AskSource.Fixture);

            if (!closed && !dailyLimit.IsExempt(user))
            {
                if (!await dailyLimit.CanOpenAsync(user, candidate.Id))
                    throw new ForecastException(Lang.T(
                        $"Günlük analiz hakkın doldu ({dailyLimit.Limit}/{dailyLimit.Limit}). Bugün açtığın maçları sormaya devam edebilirsin.",
                        $"You have used all your daily analyses ({dailyLimit.Limit}/{dailyLimit.Limit}). You can still ask about the matches you opened today.",
                        $"Du hast alle Analysen für heute aufgebraucht ({dailyLimit.Limit}/{dailyLimit.Limit}). Zu den heute geöffneten Spielen kannst du weiter fragen."),
                        StatusCodes.Status429TooManyRequests);

                await dailyLimit.RecordAsync(user, candidate.Id);
            }
        }

        try
        {
            // Resmi 11, güncel skor ve kadroyla uzlaştırılmış eksikler; alınamazsa kayıttaki hali kullanılır.
            forecast = await forecasts.WithLiveDetailsAsync(forecast, false, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Live details of fixture {FixtureId} could not be added for the AI chat.", candidate.Id);
        }

        return (forecast, kind);
    }

    private async Task<Context?> HistoryContextAsync(IReadOnlyList<string> words, CancellationToken cancellationToken)
    {
        var from = clock.GetIstanbulToday().AddDays(-HistoryDays).ToDateTime(TimeOnly.MinValue);
        var best = Best(words, await CandidatesAsync(db.Forecasts.AsNoTracking().Where(f => f.Kickoff >= from), cancellationToken));
        if (best.Count == 0)
            return null;

        // Yalnızca soruda geçen takımlar: rakibin diğer maçları cevaba karışmasın.
        var teams = best.SelectMany(c => new[] { c.Home, c.Away }).Where(t => TeamMentions.Score(words, t, "") >= 1).Distinct().ToList();
        var past = await PastOfTeamsAsync(teams, 0, clock.GetUtcNow(), cancellationToken);
        if (past.Sources.Count == 0)
            return null;

        return new Context($"Bu takımların bugün ve yarın{(calendar.Read() is null ? "" : " ya da önümüzdeki haftaların fikstüründe")} maçı görünmüyor.\n{past.Text}", past.Sources.Take(MaxSources).ToList(), 0);
    }

    // Takımların verilen andan önceki son maçları: tahmin ve kesin sonuç, en yeni önce.
    private async Task<(string Text, List<AskSource> Sources)> PastOfTeamsAsync(IReadOnlyList<string> teams, int exceptFixtureId, DateTimeOffset before,
        CancellationToken cancellationToken)
    {
        var names = teams.SelectMany(TeamNames.Variants).ToList();
        var until = TimeZoneInfo.ConvertTime(before, IstanbulTime.Zone).DateTime;
        var rows = await db.Forecasts.AsNoTracking()
            .Where(f => (names.Contains(f.HomeTeam) || names.Contains(f.AwayTeam)) && f.Kickoff < until && f.FixtureId != exceptFixtureId)
            .OrderByDescending(f => f.Kickoff)
            .Take(MaxSimilar)
            .Select(f => new { f.FixtureId, f.ResultJson })
            .ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.FixtureId).ToList();
        var results = await db.MatchResults.AsNoTracking()
            .Where(r => ids.Contains(r.FixtureId))
            .ToDictionaryAsync(r => r.FixtureId, cancellationToken);

        var text = new StringBuilder();
        var sources = new List<AskSource>();
        foreach (var row in rows)
        {
            if (Parse(row.ResultJson) is not { } forecast)
                continue;

            text.Append(AskPrompt.DescribePast(forecast, results.GetValueOrDefault(row.FixtureId), clock.GetUtcNow()));
            sources.Add(new AskSource(AskSource.Similar, row.FixtureId, $"{forecast.Match.HomeTeam} – {forecast.Match.AwayTeam}"));
        }

        return sources.Count == 0 ? ("", sources) : ($"TAKIMLARIN GEÇMİŞ MAÇLARI:\n{text}", sources);
    }

    private ForecastResult? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ForecastResult>(TeamNames.Fix(json), JsonSerializerOptions.Web);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "A saved forecast could not be read for the AI chat.");

            return null;
        }
    }

    // Günün maçları (önem sırasıyla, en çok MaxDayMatches): tahmini hazır olanların kısa özeti. Ana sayfadaki öne çıkan maçlar gibi günlük haktan düşmez.
    private async Task<Context?> DayContextAsync(IReadOnlyList<Candidate> candidates, int dayOffset, bool guest, CancellationToken cancellationToken)
    {
        var day = clock.GetIstanbulToday().AddDays(dayOffset);
        var matches = candidates
            .Where(c => c.Match is { } m && IstanbulTime.LocalDate(c.Kickoff) == day && (!guest || ForecastService.ClosedReason(m, clock.GetLocalNow()) is null))
            .OrderByDescending(c => FeaturedImportance.Score(c.Match!, null))
            .ThenBy(c => c.Kickoff)
            .ToList();
        var ids = matches.Select(c => c.Id).ToList();
        var analyzed = (await db.Forecasts.AsNoTracking().Where(f => ids.Contains(f.FixtureId)).Select(f => f.FixtureId).ToListAsync(cancellationToken)).ToHashSet();

        var text = new StringBuilder();
        var sources = new List<AskSource>();
        foreach (var candidate in matches.Where(c => analyzed.Contains(c.Id)).Take(MaxDayMatches))
        {
            var cached = await cache.GetAsync<ForecastResult>(CacheKeys.Forecast(candidate.Id));
            if ((cached ?? await forecasts.GetStoredForecastAsync(candidate.Id, cancellationToken)) is not { } forecast)
                continue;

            text.Append(AskPrompt.DescribeShort(forecast, clock.GetUtcNow()));
            sources.Add(new AskSource(cached is null ? AskSource.Database : AskSource.Cache, candidate.Id, Name(candidate)));
        }

        return sources.Count == 0
            ? null
            : new Context($"{(dayOffset == 0 ? "BUGÜNÜN" : "YARININ")} ANALİZİ HAZIR MAÇLARI (1 ev sahibi, X beraberlik, 2 deplasman):\n{text}", sources.Take(MaxSources).ToList(), 0);
    }

    private static string Name(Candidate c) => $"{c.Home} – {c.Away}";

    // Sohbetin günlük AI çağrı sınırı; sayı okunamazsa sınır yok sayılır (fail-open).
    private async Task EnsureWithinDailyLimitAsync(CancellationToken cancellationToken)
    {
        var limit = options.Value.DailyCallLimit;
        if (limit <= 0)
            return;

        int calls;
        try
        {
            calls = await usage.AskCallsTodayAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Today's AI chat call count could not be read; continuing without the limit.");

            return;
        }

        if (calls >= limit)
            throw new ForecastException(Lang.T("Yapay zeka sohbetinin bugünkü soru sınırı doldu. Yarın tekrar deneyebilirsin.",
                "The AI chat has reached today's question limit. Please try again tomorrow.",
                "Der KI-Chat hat das heutige Fragenlimit erreicht. Bitte versuche es morgen erneut."), StatusCodes.Status429TooManyRequests);
    }

    private async Task<string> CompleteAsync(string prompt, int fixtureId, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        AiCompletion completion;
        try
        {
            completion = await ai.CompleteAsync(AskPrompt.System, prompt, options.Value.ThinkingLevel, cancellationToken);
        }
        catch (ForecastException ex)
        {
            await RecordAsync(fixtureId, null, ex.UpstreamStatusCode ?? ex.StatusCode, watch.Elapsed);

            throw;
        }

        await RecordAsync(fixtureId, completion, null, watch.Elapsed);

        return AskPrompt.ParseAnswer(completion.Text)
            ?? throw new ForecastException(Lang.T("Yapay zeka cevap veremedi. Tekrar dener misin ?", "The AI could not answer. Please try again.",
                "Die KI konnte nicht antworten. Bitte versuche es erneut."));
    }

    // Kullanım kaydı cevabı engellemez (fail-open).
    private async Task RecordAsync(int fixtureId, AiCompletion? completion, int? failedStatusCode, TimeSpan duration)
    {
        try
        {
            await usage.RecordPurposeAsync(fixtureId, AiUsagePurpose.Ask, completion, failedStatusCode, duration, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "AI chat usage could not be recorded.");
        }
    }
}

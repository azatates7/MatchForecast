namespace MatchForecast.Models.Response;

// GET /api/ai-usage: seçilen dönemin toplamları ve gün/amaç/sağlayıcı/model kırılımı (en yeni gün önce). Tarihler İstanbul saatidir.
// Purpose: "Forecast" (tahmin üretimi) | "Absences" (eksik oyuncu araması). SearchQueries: Google araması sorgu sayısı.
public sealed record AiUsageReportResponse(
    DateOnly From,
    DateOnly To,
    AiUsageTotalsResponse Totals,
    IReadOnlyList<AiUsageDailyResponse> Daily,
    AiUsageSearchMonthResponse SearchMonth,
    ApiFootballQuotaResponse? ApiFootball = null, // Henüz API-Football isteği yapılmadıysa null
    ApiFootballRequestsResponse? ApiFootballRequests = null);

/*
 * Seçilen dönemdeki API-Football istekleri (api_football_requests; en çok 30 gün tutulur). Endpoints: uç noktaya göre
 * (çoktan aza), Daily: güne göre (yeniden eskiye), Recent: son istekler (önce hatalılar değil, zamana göre; en çok 50).
 */
public sealed record ApiFootballRequestsResponse(
    int Requests,
    int Failures,
    int AverageDurationMs,
    IReadOnlyList<ApiFootballEndpointResponse> Endpoints,
    IReadOnlyList<ApiFootballDailyResponse> Daily,
    IReadOnlyList<ApiFootballRequestResponse> Recent);

public sealed record ApiFootballEndpointResponse(string Endpoint, int Requests, int Failures, int AverageDurationMs);

public sealed record ApiFootballDailyResponse(DateOnly Date, int Requests, int Failures);

public sealed record ApiFootballRequestResponse(
    DateTimeOffset At,
    string Endpoint,
    string? Query,
    int StatusCode,
    bool Success,
    string? Error,
    int DurationMs,
    int? Remaining);

/// <summary>
/// Bu ayın (seçilen dönemden bağımsız) Google araması sayacı. Limit: Absences:MonthlySearchLimit (0 = sınırsız);
/// Used >= Limit iken eksik oyuncu araması durur. FreeQuota: Absences:FreeSearchesPerMonth (ücretsiz kota).
/// </summary>
public sealed record AiUsageSearchMonthResponse(int Used, int Limit, int FreeQuota);

public sealed record AiUsageTotalsResponse(
    int Calls,
    int Failures,
    long InputTokens,
    long OutputTokens,
    decimal EstimatedCostUsd,
    int AverageDurationMs,
    int SearchQueries);

public sealed record AiUsageDailyResponse(
    DateOnly Date,
    string Purpose,
    string Provider,
    string Model,
    int Calls,
    int Failures,
    long InputTokens,
    long OutputTokens,
    int SearchQueries,
    decimal EstimatedCostUsd);
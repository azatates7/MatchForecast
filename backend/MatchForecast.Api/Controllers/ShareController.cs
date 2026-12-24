using System.Globalization;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Common.Extensions;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MatchForecast.Api.Controllers;

/*
 * Paylaşım önizlemesi: GET api/share/{id} (nginx /m/{id} adresini buraya yönlendirir).
 * - WhatsApp, Telegram, X gibi uygulamalar bağlantının önizlemesi için sayfayı okur ama JavaScript çalıştırmaz; bu yüzden paylaşılan adres /m/{id}'dir. nginx /match/{id} adresini açan bilinen önizleme botlarını da buraya gönderir (preview=true: yönlendirme yazılmaz, yoksa bot aynı adrese dönerdi). Dönen küçük HTML'de maça özel Open Graph etiketleri (başlık: takımlar; açıklama: lig, gün, saat) ve genel görsel (/og-image.png) vardır. Tarayıcı sayfayı açınca hemen uygulamadaki maça (/match/{id}) geçer.
 * - Anonimdir (önizleme botları giriş yapmaz), bu yüzden API-Football'a ve yapay zekaya hiç gitmez: maç önbellekteki fikstürden, yoksa kayıtlı tahmindeki maçtan okunur. İkisi de yoksa genel önizleme döner. Tahmin içeriği (skor, olasılık) yazılmaz: misafir sınırları ve günlük hak bu yoldan aşılmasın.
 */
[ApiController]
public sealed class ShareController(IRedisCacheService cache, ForecastService forecasts, TimeProvider clock) : ControllerBase
{
    /// <summary>
    /// Maçın paylaşım önizlemesi (Open Graph etiketli HTML); tarayıcıyı uygulamadaki maça yönlendirir.
    /// </summary>
    /// <param name="id">Maç numarası.</param>
    /// <param name="forwardedProto">nginx'in ilettiği X-Forwarded-Proto başlığı; yoksa istekteki şema kullanılır.</param>
    /// <param name="cancellationToken">İptal tokenı</param>
    /// <param name="preview">true: /match/{id} adresini okuyan önizleme botu; yönlendirme yazılmaz ve ortak önbelleğe alınmaz (aynı adres tarayıcıya uygulamayı verir).</param>
    /// <returns>text/html sayfa (5 dakika önbelleklenebilir).</returns>
    [AllowAnonymous]
    [HttpGet("api/share/{id:int}")]
    public async Task<ContentResult> Preview(int id, [FromHeader(Name = "X-Forwarded-Proto")] string? forwardedProto, CancellationToken cancellationToken,
        [FromQuery] bool preview = false)
    {
        var match = await cache.GetAsync<MatchSummary>(CacheKeys.Fixture(id))
                    ?? (await forecasts.GetStoredForecastAsync(id, cancellationToken))?.Match;
        Response.Headers.CacheControl = preview ? "private, max-age=300" : "public, max-age=300";

        return Content(Html(match, id, Origin(forwardedProto), clock.GetLocalNow(), !preview), "text/html; charset=utf-8");
    }

    // Sitenin adresi: nginx'in ilettiği Host ve X-Forwarded-Proto (Open Graph görsel ve adreste tam adres ister).
    private string Origin(string? forwardedProto)
    {
        var scheme = forwardedProto is { Length: > 0 } ? forwardedProto : Request.Scheme;

        return $"{scheme}://{Request.Host}";
    }

    /// <summary>
    /// Önizleme sayfası: maç bilinmiyorsa genel başlık ve açıklama.
    /// </summary>
    /// <param name="match">Maç; bilinmiyorsa null.</param>
    /// <param name="id">Maç numarası (yönlendirme adresi).</param>
    /// <param name="origin">Sitenin adresi ("https://matchforecast.online").</param>
    /// <param name="now">Şimdiki an ("Bugün" / "Yarın" için).</param>
    /// <param name="redirect">Tarayıcı uygulamadaki maça yönlendirilsin mi.</param>
    /// <returns>HTML metni.</returns>
    public static string Html(MatchSummary? match, int id, string origin, DateTimeOffset now, bool redirect = true)
    {
        var title = match is null ? "Maç Analiz" : $"{match.HomeTeam} – {match.AwayTeam}";
        var description = match is null
            ? "Yapay zeka destekli maç analizi: form, eksikler, hakem ve en olası tahminler."
            : $"{match.League} · {When(match.Kickoff, now)} · Yapay zeka destekli maç analizi";
        var app = $"/match/{id}";
        var refresh = redirect ? $"<meta http-equiv=\"refresh\" content=\"0;url={app}\">\n" : string.Empty;
        // WebUtility.HtmlEncode Türkçe harfleri (ç, ü …) &#231; gibi kodluyor; yalnızca HTML'i bozan beş karakter kaçışlanır.
        string E(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#39;");

        return $$"""
            <!doctype html>
            <html lang="tr">
            <head>
            <meta charset="utf-8">
            <title>{{E(title)}} · Maç Analiz</title>
            <meta name="description" content="{{E(description)}}">
            <meta property="og:type" content="website">
            <meta property="og:site_name" content="Maç Analiz">
            <meta property="og:title" content="{{E(title)}}">
            <meta property="og:description" content="{{E(description)}}">
            <meta property="og:url" content="{{E($"{origin}/match/{id}")}}">
            <meta property="og:image" content="{{E($"{origin}/og-image.png")}}">
            <meta property="og:image:width" content="1200">
            <meta property="og:image:height" content="630">
            <meta name="twitter:card" content="summary_large_image">
            {{refresh}}</head>
            <body><a href="{{app}}">{{E(title)}}</a></body>
            </html>
            """;
    }

    // "Bugün 20:00", "Yarın 20:00", "Cumartesi 20:00" (6 gün içinde), sonrası "20 Aralık 20:00"; İstanbul saatiyle.
    private static string When(DateTimeOffset kickoff, DateTimeOffset now)
    {
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        var at = TimeZoneInfo.ConvertTime(kickoff, IstanbulTime.Zone);
        var days = DateOnly.FromDateTime(at.DateTime).DayNumber - DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, IstanbulTime.Zone).DateTime).DayNumber;
        var day = days switch
        {
            0 => "Bugün",
            1 => "Yarın",
            > 1 and < 7 => at.ToString("dddd", tr),
            _ => at.ToString("d MMMM", tr),
        };

        return $"{day} {at.ToString("HH:mm", tr)}";
    }
}
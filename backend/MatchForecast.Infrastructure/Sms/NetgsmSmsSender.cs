using System.Net.Http.Json;
using System.Text.Json;
using MatchForecast.Infrastructure.Options;
using Microsoft.Extensions.Options;

namespace MatchForecast.Infrastructure.Sms;

/*
 * Netgsm REST v2 ile SMS: POST sms/rest/v2/send, Basic auth (UserCode:Password), gövde { msgheader, encoding, messages: [{ msg, no }] }.
 * - Başarılı cevapta "code" "00"dır; diğer kodlar (yetki, başlık, bakiye) hata sayılır ve kodla birlikte exception fırlatılır.
 * - Numara Netgsm'in yurt içi biçimine çevrilir: "+905321234567" → "5321234567".
 * - encoding TR: mesajdaki Türkçe karakterler bozulmasın.
 * - Enabled=false iken gönderim yapılmaz, InvalidOperationException fırlatılır.
 */
public sealed class NetgsmSmsSender(HttpClient http, IOptions<SmsOptions> options) : ISmsSender
{
    /// <summary>
    /// SMS gönderir.
    /// </summary>
    /// <param name="phone">E.164 biçiminde numara (ör. +905321234567)</param>
    /// <param name="message">Mesaj metni</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Gönderim tamamlanınca biten görev</returns>
    public async Task SendAsync(string phone, string message, CancellationToken cancellationToken)
    {
        var o = options.Value;
        if (!o.Enabled)
            throw new InvalidOperationException("SMS sending is disabled (Sms:Enabled=false).");

        var body = new
        {
            msgheader = o.Header,
            encoding = "TR",
            messages = new[] { new { msg = message, no = phone.StartsWith("+90", StringComparison.Ordinal) ? phone[3..] : phone.TrimStart('+') } }
        };
        using var response = await http.PostAsJsonAsync("sms/rest/v2/send", body, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Netgsm returned HTTP {(int)response.StatusCode}: {text}");

        string? code = null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("code", out var c))
                code = c.ValueKind == JsonValueKind.String ? c.GetString() : c.ToString();
        }
        catch (JsonException)
        {
            // Beklenmeyen biçim: aşağıda hata olarak işlenir.
        }

        if (code != "00")
            throw new HttpRequestException($"Netgsm rejected the SMS (code {code ?? "?"}): {text}");
    }
}
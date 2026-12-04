// using System.Net.Http.Headers;
// using System.Net.Http.Json;
// using System.Text.Json;

// namespace MatchForecast.Infrastructure.AI.Groq;

// public sealed class GroqForecastClient(
//     HttpClient http,
//     IOptions<AiOptions> options,
//     ILogger<GroqForecastClient> logger) : IForecastAiClient
// {
//     private readonly AiProviderOptions _opt = options.Value.Groq;
//     private readonly int _maxTokens = options.Value.MaxTokens;

//     public async Task<AiCompletion> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct)
//     {
//         if (string.IsNullOrWhiteSpace(_opt.ApiKey))
//         {
//             logger.LogError("Ai:Groq:ApiKey configuration is missing or empty.");
//             throw new ForecastException(
//                 Lang.T("Ai:Groq:ApiKey tanımlı değil. user-secrets ile ekleyin.", "Ai:Groq:ApiKey is not set. Add it with user-secrets."),
//                 StatusCodes.Status500InternalServerError);
//         }

//         var body = new
//         {
//             model = _opt.Model,
//             messages = new[]
//             {
//                 new { role = "system", content = systemPrompt },
//                 new { role = "user", content = userPrompt }
//             },
//             max_tokens = _maxTokens,
//             temperature = 0.3
//         };

//         var (status, raw) = await PostWithRetryAsync("chat/completions", body, ct);

//         if (status is < 200 or >= 300)
//         {
//             logger.LogError("Groq API call failed with status code {StatusCode}. ApiKey: {ApiKey}. Raw response: {Raw}", status, _opt.MaskedApiKey(), raw);
//             throw AiUpstreamError.Create("Groq", status);
//         }

//         using var doc = JsonDocument.Parse(raw);
//         if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
//         {
//             logger.LogError("Groq API returned no choices. Raw response: {Raw}", raw);
//             throw new ForecastException(Lang.T("AI servisi yanıt üretmedi (boş yanıt).", "The AI service produced no answer (empty response)."));
//         }

//         var choice = choices[0];
//         var text = choice.TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var content)
//             ? content.GetString() ?? ""
//             : "";

//         if (string.IsNullOrWhiteSpace(text))
//         {
//             var reason = choice.TryGetProperty("finish_reason", out var fr) ? fr.GetString() : "UNKNOWN";
//             logger.LogError("Groq API returned empty text. FinishReason: {Reason}. Raw response: {Raw}", reason, raw);
//             throw new ForecastException(reason == "length"
//                 ? Lang.T("AI yanıtı token limitine takıldı. Ai:MaxTokens değerini artırın.", "The AI response hit the token limit. Increase Ai:MaxTokens.")
//                 : Lang.T($"AI servisi boş yanıt döndü (finish_reason: {reason}).", $"The AI service returned an empty response (finish_reason: {reason})."));
//         }

//         var usage = doc.RootElement.TryGetProperty("usage", out var u) ? u : default;
//         var promptTokens = AiCompletion.ReadInt(usage, "prompt_tokens");
//         var completionTokens = AiCompletion.ReadInt(usage, "completion_tokens");

//         return new AiCompletion(text, promptTokens, completionTokens);
//     }

//     private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

//     private async Task<(int Status, string Raw)> PostWithRetryAsync(string url, object body, CancellationToken ct)
//     {
//         for (var attempt = 0; ; attempt++)
//         {
//             using var req = new HttpRequestMessage(HttpMethod.Post, url);
//             req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _opt.ApiKey);
//             req.Content = JsonContent.Create(body);

//             using var res = await http.SendAsync(req, ct);
//             var raw = await res.Content.ReadAsStringAsync(ct);
//             var status = (int)res.StatusCode;

//             // Groq ücretsiz katmanda dakika limiti dolarsa 429 döner; kısa bekleyip tekrar denemek faydalıdır.
//             if (status is not (429 or 500 or 503 or 504) || attempt == RetryDelays.Length)
//                 return (status, raw);

//             logger.LogWarning("Groq API returned {Status}, retrying in {Delay}s (attempt {Attempt})",
//                 status, RetryDelays[attempt].TotalSeconds, attempt + 1);
//             await Task.Delay(RetryDelays[attempt], ct);
//         }
//     }
// }
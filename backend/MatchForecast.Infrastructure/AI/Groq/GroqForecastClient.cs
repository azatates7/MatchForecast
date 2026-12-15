using System.Net.Http.Json;
using System.Text.Json;
using MatchForecast.Models.Common;
using MatchForecast.Infrastructure.Options;
using Microsoft.Extensions.Options;

namespace MatchForecast.Infrastructure.AI.Groq;

/*
 * Groq istemcisi (OpenAI uyumlu Chat Completions: POST {BaseUrl}chat/completions); Ai:Provider "Groq" olduğunda kullanılır.
 * - response_format json_object: model geçerli JSON döndürmeye zorlanır (Ollama'daki format="json" karşılığı). Groq bu modda mesajlarda "JSON" kelimesini ister; tahmin ve ikinci yarı prompt'ları bunu zaten içerir.
 * - Ücretsiz katman sınırları model başınadır (ör. gpt-oss-120b: dakikada 8K, günde 200K token). Aşılınca 429 döner ve AiUpstreamError "kota dolu" mesajını gösterir. Dakikalık sınıra istenen en yüksek çıktı da sayıldığı için Ai:Groq:MaxTokens ile Ai:MaxTokens'tan bağımsız (daha düşük) tutulur.
 * - gpt-oss modelleri düşünür; Ai:Groq:ThinkingLevel reasoning_effort olarak gönderilir (low / medium / high; "minimal" low sayılır). Bu parametreyi desteklemeyen modellere (ör. llama) gönderilmez, yoksa Groq 400 döner.
 */
public sealed class GroqForecastClient(
    HttpClient http,
    IOptions<AiOptions> options,
    ILogger<GroqForecastClient> logger) : IForecastAiClient
{
    private readonly AiProviderOptions _opt = options.Value.Groq;
    private readonly int _maxTokens = options.Value.Groq.MaxTokens > 0 ? options.Value.Groq.MaxTokens : options.Value.MaxTokens;

    public async Task<AiCompletion> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_opt.ApiKey))
        {
            logger.LogError("Ai:Groq:ApiKey configuration is missing or empty.");
            throw new ForecastException(Lang.T("Ai:Groq:ApiKey tanımlı değil. user-secrets ile ekleyin.", "Ai:Groq:ApiKey is not set. Add it with user-secrets."),
                StatusCodes.Status500InternalServerError);
        }

        var body = new Dictionary<string, object>
        {
            ["model"] = _opt.Model,
            ["max_completion_tokens"] = _maxTokens,
            ["response_format"] = new { type = "json_object" },
            ["messages"] = new[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt }
            }
        };
        if (ReasoningEffort(_opt.Model, _opt.ThinkingLevel) is { } effort)
            body["reasoning_effort"] = effort;

        using var res = await http.PostAsJsonAsync("chat/completions", body, cancellationToken);
        var raw = await res.Content.ReadAsStringAsync(cancellationToken);
        if (!res.IsSuccessStatusCode)
        {
            logger.LogError("Groq API call failed with status code {StatusCode}. ApiKey: {ApiKey}. Raw response: {Raw}", (int)res.StatusCode, _opt.MaskedApiKey(), raw);
            throw AiUpstreamError.Create("Groq", (int)res.StatusCode);
        }

        using var doc = JsonDocument.Parse(raw);
        var choice = doc.RootElement.GetProperty("choices")[0];
        var text = choice.GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
        // "length": cevap max_completion_tokens'ta kesildi; yarım JSON ayrıştırma hatası yerine anlaşılır hata (Ollama ile aynı).
        if (choice.TryGetProperty("finish_reason", out var reason) && reason.GetString() == "length")
        {
            logger.LogWarning("Groq response was truncated at {MaxTokens} tokens (finish_reason=length).", _maxTokens);
            throw new ForecastException(Lang.T("AI yanıtı token limitine takıldı. Ai:MaxTokens değerini artırın.",
                "The AI response hit the token limit. Increase Ai:MaxTokens."));
        }

        var usage = doc.RootElement.TryGetProperty("usage", out var u) ? u : default;

        return new AiCompletion(text, AiCompletion.ReadInt(usage, "prompt_tokens"), AiCompletion.ReadInt(usage, "completion_tokens"));
    }

    // Yalnızca gpt-oss modelleri reasoning_effort kabul eder; seviye boşsa ya da tanınmıyorsa modelin varsayılanı kalır.
    public static string? ReasoningEffort(string model, string? level)
    {
        if (!model.Contains("gpt-oss", StringComparison.OrdinalIgnoreCase))
            return null;

        return level?.Trim().ToLowerInvariant() switch
        {
            "minimal" or "low" => "low",
            "medium" => "medium",
            "high" => "high",
            _ => null
        };
    }
}
using System.Text.Json;

namespace MatchForecast.Infrastructure.AI;

public interface IForecastAiClient
{
    /// <summary>
    /// Sistem ve kullanıcı prompt'unu gönderir; modelin düz metin cevabını ve token kullanımını döner.
    /// </summary>
    Task<AiCompletion> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken);

    /// <summary>
    /// Bu çağrıya özel düşünme seviyesiyle gönderir; seviyeyi desteklemeyen sağlayıcı kendi ayarını kullanır.
    /// </summary>
    /// <param name="systemPrompt">Sistem prompt'u.</param>
    /// <param name="userPrompt">Kullanıcı prompt'u.</param>
    /// <param name="thinkingLevel">minimal / low / medium / high; boşsa sağlayıcının genel ayarı.</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Modelin cevabı ve token kullanımı.</returns>
    Task<AiCompletion> CompleteAsync(string systemPrompt, string userPrompt, string? thinkingLevel, CancellationToken cancellationToken) =>
        CompleteAsync(systemPrompt, userPrompt, cancellationToken);
}

/*
 * Modelin cevabı ve sağlayıcının bildirdiği token sayıları (bildirmezse null).
 * OutputTokens, düşünme (thinking) token'larını da içerir: sağlayıcılar onları çıktı olarak faturalar.
 */
public sealed record AiCompletion(string Text, int? InputTokens = null, int? OutputTokens = null)
{
    // Sağlayıcı cevabındaki usage nesnesinden tam sayı alanı okur; alan yoksa veya sayı değilse null.
    public static int? ReadInt(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : null;
}
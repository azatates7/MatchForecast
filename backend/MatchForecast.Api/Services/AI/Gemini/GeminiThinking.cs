namespace MatchForecast.Api.Services.AI.Gemini;

/*
 * Gemini generationConfig: maxOutputTokens + isteğe bağlı düşünme seviyesi (thinkingConfig.thinkingLevel).
 * Gemini 3 modelleri varsayılan olarak düşünür (ör. gemini-3.6-flash: medium); düşük seviye cevap süresini belirgin kısaltır.
 * Geçerli değerler modele göre değişir (minimal / low / medium / high; "minimal" her modelde yok). Boş bırakılırsa alan gönderilmez ve model kendi varsayılanını kullanır (thinkingLevel'ı tanımayan eski modeller için de güvenli).
 */
public static class GeminiThinking
{
    public static Dictionary<string, object> GenerationConfig(int maxOutputTokens, string? thinkingLevel)
    {
        var config = new Dictionary<string, object> { ["maxOutputTokens"] = maxOutputTokens };
        if (!string.IsNullOrWhiteSpace(thinkingLevel))
            config["thinkingConfig"] = new Dictionary<string, object> { ["thinkingLevel"] = thinkingLevel.Trim().ToLowerInvariant() };
        
        return config;
    }
}
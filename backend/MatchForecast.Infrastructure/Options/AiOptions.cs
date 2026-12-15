namespace MatchForecast.Infrastructure.Options;

public sealed class AiOptions
{
    public const string Section = "Ai";

    // Kullanılacak sağlayıcı: "Gemini", "Claude", "Groq" veya "Ollama"; değiştirince API yeniden başlatılmalı.
    public string Provider { get; set; } = string.Empty;
    public int MaxTokens { get; set; } = 8000;
    public int CacheMinutes { get; set; } = 1440;

    /*
     * Günlük AI çağrı sınırı (İstanbul takvim günü; araştırma + tahmin + ikinci yarı, başarısızlar dahil; ai_usages satır sayısı). 0 = sınırsız.
     * Dolunca yeni analiz üretilmez (gece işi, maç öncesi yenileme ve kullanıcı isteği); hazır tahminler görünmeye devam eder. Admin'in "Yeniden analiz et"i sınırdan etkilenmez.
     * Yumuşak sınır: aynı anda çalışan birkaç çağrı sınırı biraz aşabilir. Önerilen: gece işi (en çok 40 maç x 2 çağrı) + maç öncesi yenileme (40 x 2) + kullanıcı / yedek payı = 200.
     */
    public int DailyCallLimit { get; set; }

    // Sondaki "/" zorunlu: HttpClient göreli yolu bu adrese ekler.
    public AiProviderOptions Gemini { get; set; } = new()
    {
        BaseUrl = "https://generativelanguage.googleapis.com/v1beta/",
        Model = "gemini-3.1-flash-lite"
    };

    public AiProviderOptions Claude { get; set; } = new()
    {
        BaseUrl = "https://api.anthropic.com/",
        Model = "claude-sonnet-5-5"
    };

    /*
     * Groq (OpenAI uyumlu uç nokta). Model: https://console.groq.com/docs/models
     * - Varsayılan openai/gpt-oss-120b: llama-3.3-70b'den ucuz ($0.15 / $0.60) ve ücretsiz katmanda günlük token sınırı iki katı.
     * - ThinkingLevel: gpt-oss için reasoning_effort (low / medium / high); diğer modellere gönderilmez.
     * - MaxTokens: Groq dakikalık token sınırına istenen en yüksek çıktıyı da sayar; Ai:MaxTokens (8000) ücretsiz katmanda isteği tek başına sınır dışına itebilir. 0 ise Ai:MaxTokens kullanılır.
     */
    public AiProviderOptions Groq { get; set; } = new()
    {
        BaseUrl = "https://api.groq.com/openai/v1/",
        Model = "openai/gpt-oss-120b",
        MaxTokens = 4000
    };

    // Yerel (veya uzak) Ollama sunucusu; bulut sağlayıcılarından farklı ayarları olduğu için ayrı sınıf.
    public OllamaOptions Ollama { get; set; } = new();

    // Program.cs ile aynı kural: Ai:Provider boşsa Gemini. Tahmin kaydı ve AI kullanım kaydı bu adları yazar.
    public (string Provider, string Model) CurrentModel()
    {
        var provider = string.IsNullOrWhiteSpace(Provider) ? "Gemini" : Provider.Trim();
        var model = provider.ToLowerInvariant() switch
        {
            "gemini" => Gemini.Model,
            "claude" => Claude.Model,
            "groq" => Groq.Model,
            "ollama" => Ollama.Model,
            _ => string.Empty
        };

        return (provider, model);
    }

    // Etkin sağlayıcının 1M token fiyatları (USD); tanımsızsa 0 (ör. ücretsiz katman, yerel Ollama).
    public (decimal InputPer1M, decimal OutputPer1M) CurrentPrices() =>
        CurrentModel().Provider.ToLowerInvariant() switch
        {
            "gemini" => (Gemini.InputPricePer1M, Gemini.OutputPricePer1M),
            "claude" => (Claude.InputPricePer1M, Claude.OutputPricePer1M),
            "groq" => (Groq.InputPricePer1M, Groq.OutputPricePer1M),
            "ollama" => (Ollama.InputPricePer1M, Ollama.OutputPricePer1M),
            _ => (0m, 0m)
        };
}

public sealed class AiProviderOptions
{
    public string BaseUrl { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "";

    // Yalnızca Groq: bu sağlayıcıya gönderilen en yüksek çıktı token'ı; 0 ise Ai:MaxTokens.
    public int MaxTokens { get; set; }

    // 1M token başına USD fiyatı; yalnızca AI kullanım raporundaki tahmini maliyet için. Ücretsiz katmanda 0 bırakılır.
    public decimal InputPricePer1M { get; set; }
    public decimal OutputPricePer1M { get; set; }

    // Yalnızca Gemini: tahmin çağrısının düşünme seviyesi (minimal / low / medium / high). Boşsa modelin varsayılanı.
    // Varsayılan "low": tahmin, hazır verinin yorumlanmasıdır; derin düşünme süreyi uzatır, belirgin kazanç sağlamaz.
    public string ThinkingLevel { get; set; } = "low";

    // Hata mesajlarında hangi anahtarın kullanıldığını göstermek için ilk 4 ve son 4 karakter (ör. "AIza…x9Kf").
    public string MaskedApiKey() =>
        string.IsNullOrWhiteSpace(ApiKey) ? "(Boş)"
        : ApiKey.Length <= 12 ? "****"
        : $"{ApiKey[..4]}…{ApiKey[^4..]}";
}

/*
 * Ollama ayarları (Ai:Ollama).
 * - BaseUrl: Ollama varsayılan olarak http://localhost:11434 adresinde dinler. API Docker içinde çalışıyorsa
 *   "http://host.docker.internal:11434/" kullanılmalı. Sondaki "/" zorunlu.
 * - Model: Önceden "ollama pull <model>" ile indirilmiş olmalı; yoksa Ollama 404 döner.
 * - ApiKey: Yerel Ollama anahtar istemez. Ollama Cloud veya önünde kimlik doğrulamalı bir reverse proxy varsa doldurulur ve "Authorization: Bearer {ApiKey}" olarak gönderilir.
 * - TimeoutSeconds: Yerel modeller (özellikle CPU'da) bulut API'lerinden çok daha yavaştır; 90 sn yetmeyebilir.
 * - ContextLength (num_ctx): Ollama, bağlam penceresini aşan prompt'u HATA VERMEDEN baştan keser. Oranlı maçlarda prompt 400 seçeneğe kadar çıkabildiği için varsayılan pencere (birkaç bin token) yetmez; sistem prompt'u kesilirse model JSON kuralını "görmez". Değer büyüdükçe RAM/VRAM kullanımı artar.
 */
public sealed class OllamaOptions
{
    public string BaseUrl { get; set; } = "http://localhost:11434/";
    public string Model { get; set; } = "qwen3:8b";
    public string ApiKey { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 300;
    public int ContextLength { get; set; } = 16384;

    // Yerel Ollama ücretsizdir; Ollama Cloud kullanılıyorsa doldurulur (1M token başına USD).
    public decimal InputPricePer1M { get; set; }
    public decimal OutputPricePer1M { get; set; }
}
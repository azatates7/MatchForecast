namespace MatchForecast.Api.Options;

/*
 * "Bana Sor" ayarları (Ask bölümü).
 * - DailyCallLimit: tüm kullanıcılar için günlük AI çağrısı (İstanbul günü, ai_usages Purpose = Ask); 0 = sınırsız. Ai:DailyCallLimit'ten ayrıdır: sohbet, gece analizi ve maç öncesi yenilemenin payını tüketmez.
 * - CacheMinutes: aynı soru aynı verilerle yeniden sorulursa cevap bu süre önbellekten döner (AI çağrılmaz).
 * - ThinkingLevel: yalnızca sohbetin düşünme seviyesi (Gemini); cevap hazır kayıtlardan yazıldığı için en düşüğü. Boşsa Ai:Gemini:ThinkingLevel.
 * Kullanıcı başına istek sınırı RateLimiting:AskPermitLimit / AskWindowMinutes.
 */
public sealed class AskOptions
{
    public const string Section = "Ask";

    public bool Enabled { get; set; } = true;
    public int DailyCallLimit { get; set; } = 300;
    public int CacheMinutes { get; set; } = 30;
    public string ThinkingLevel { get; set; } = "minimal";
}

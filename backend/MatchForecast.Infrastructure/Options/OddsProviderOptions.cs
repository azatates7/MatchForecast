namespace MatchForecast.Infrastructure.Options;

/*
 * - QuotaWarnPercent: API-Football günlük kotasından kalan istek bu yüzdeye (veya altına) inince yöneticiye günde bir kez uyarı maili gider; kota tamamen bitince ayrıca bir mail daha. 0 = uyarı yok. Varsayılan 20 (ücretsiz planda 20 istek).
 * - Sources: hangi veri grubunun hangi kaynaktan geleceği ("ApiFootball" / "Bzzoiro"); yönetim panelinden değiştirilir, yeniden başlatma gerekmez (FootballSources).
 */
public sealed class OddsProviderOptions
{
    public const string Section = "OddsProvider";

    public string BaseUrl { get; set; } = "https://v3.football.api-sports.io/";
    public string ApiKey { get; set; } = string.Empty;
    public string Timezone { get; set; } = "Europe/Istanbul";
    public int CacheMinutes { get; set; } = 30;
    public int QuotaWarnPercent { get; set; } = 20;
    public BzzoiroOptions Bzzoiro { get; set; } = new();
    public FootballSourceOptions Sources { get; set; } = new();
}

public sealed class BzzoiroOptions
{
    public string BaseUrl { get; set; } = "https://sports.bzzoiro.com/api/v2/";
    public string ApiKey { get; set; } = string.Empty;
}

public sealed class FootballSourceOptions
{
    public string Matches { get; set; } = "ApiFootball";
    public string Players { get; set; } = "ApiFootball";
    public string Odds { get; set; } = "ApiFootball";
}

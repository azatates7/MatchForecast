namespace MatchForecast.Infrastructure.Options;

/*
 * Maç saatindeki hava durumu (Open-Meteo). Anahtarsız ücretsiz uç noktalar ticari olmayan kullanım içindir; ticari
 * kullanımda abonelik alınıp ApiKey ve "customer-" önekli adresler (customer-api.open-meteo.com,
 * customer-geocoding-api.open-meteo.com) yazılır. Kapalıysa veya hata olursa tahmin havasız üretilir (fail-open).
 * Eşikler zorlu koşulu belirler; zorlu koşul yoksa prompt'a "etkisiz say" diye girer.
 */
public sealed class WeatherOptions
{
    public const string Section = "Weather";

    public bool Enabled { get; set; } = true;
    public string ForecastUrl { get; set; } = "https://api.open-meteo.com/v1/forecast";
    public string GeocodingUrl { get; set; } = "https://geocoding-api.open-meteo.com/v1/search";
    public string? ApiKey { get; set; }

    public double HeavyRainMm { get; set; } = 4;
    public double StrongWindKmh { get; set; } = 40;
    public double StrongGustKmh { get; set; } = 60;
    public double HeatC { get; set; } = 32;
    public double ColdC { get; set; } = -5;
}
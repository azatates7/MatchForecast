namespace MatchForecast.Models.Response;

/// <summary>
/// Başlama saatindeki hava (Open-Meteo saatlik tahmini, stat şehrinin koordinatları).
/// </summary>
/// <remarks>
/// Tahmin üretilirken alınır, prompt'a girer ve sonuçla saklanır; maç öncesi yenilemede güncellenir.
/// </remarks>
/// <param name="City">Hava durumunun alındığı şehir (stat şehri).</param>
/// <param name="Temperature">Sıcaklık, °C.</param>
/// <param name="Precipitation">Saatlik yağış, mm.</param>
/// <param name="WindSpeed">Rüzgâr hızı (10 m), km/sa.</param>
/// <param name="WindGusts">Rüzgâr hamlesi, km/sa; yoksa null.</param>
/// <param name="WeatherCode">WMO hava kodu (0 açık … 95-99 fırtına); ekranda simge ve metin buna göre seçilir.</param>
/// <param name="Conditions">Zorlu koşul kodları (MatchWeatherConditions); boşsa hava tahmini etkilememelidir.</param>
public sealed record MatchWeather(
    string City,
    double Temperature,
    double Precipitation,
    double WindSpeed,
    double? WindGusts,
    int WeatherCode,
    IReadOnlyList<string> Conditions)
{
    public bool Severe => Conditions.Count > 0;
}

public static class MatchWeatherConditions
{
    public const string HeavyRain = "heavyRain";
    public const string Snow = "snow";
    public const string Storm = "storm";
    public const string Wind = "wind";
    public const string Heat = "heat";
    public const string Cold = "cold";
}
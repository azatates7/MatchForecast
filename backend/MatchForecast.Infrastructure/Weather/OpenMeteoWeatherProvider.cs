using System.Globalization;
using System.Text.Json;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Options;

namespace MatchForecast.Infrastructure.Weather;

public interface IWeatherProvider
{
    /// <summary>
    /// Başlama saatindeki hava; şehir yoksa, tahmin aralığı dışındaysa veya hata olursa null (fail-open).
    /// </summary>
    Task<MatchWeather?> GetAsync(MatchSummary match, CancellationToken cancellationToken);

    /// <summary>
    /// İki şehir arasındaki kuş uçuşu mesafe (km); şehir koordinatları geocoding ile bulunur (30 gün önbellek).
    /// Şehirlerden biri bulunamazsa ya da hata olursa null (fail-open).
    /// </summary>
    /// <param name="fromCity">Başlangıç şehri.</param>
    /// <param name="toCity">Varış şehri.</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Mesafe (km) veya null.</returns>
    Task<double?> DistanceKmAsync(string fromCity, string toCity, CancellationToken cancellationToken);
}

/*
 * Open-Meteo: 1) şehir adından koordinat (geocoding, 30 gün önbellek), 2) koordinat + başlama saati için saatlik tahmin (1 saat önbellek; tahmin saatler içinde değişebilir). Saatlik tahmin ~16 gün ilerisini kapsar; daha uzak maçta null.
 * Aynı adlı şehirlerde (ör. birden çok "Manchester") ligin ülkesiyle eşleşen sonuç seçilir; eşleşme yoksa ilk sonuç.
 */
public sealed class OpenMeteoWeatherProvider(
    HttpClient http,
    IRedisCacheService cache,
    IOptions<WeatherOptions> options,
    ILogger<OpenMeteoWeatherProvider> logger,
    TimeProvider? clock = null) : IWeatherProvider
{
    // Saat tek yerden (DI: TimeProvider.System); testlerde doğrudan oluşturulursa sistem saati.
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private static readonly TimeSpan GeoTtl = TimeSpan.FromDays(30);
    private static readonly TimeSpan WeatherTtl = TimeSpan.FromHours(1);
    private const int ForecastDays = 15;

    private sealed record GeoPoint(double Latitude, double Longitude);

    public async Task<MatchWeather?> GetAsync(MatchSummary match, CancellationToken cancellationToken)
    {
        var opt = options.Value;
        if (!opt.Enabled || string.IsNullOrWhiteSpace(match.VenueCity))
            return null;

        var kickoff = match.Kickoff.ToUniversalTime();
        if (kickoff > _clock.GetUtcNow().AddDays(ForecastDays))
            return null;

        var key = CacheKeys.Weather(match.Id, kickoff);
        try
        {
            if (await cache.GetAsync<MatchWeather>(key) is { } cached)
                return cached;

            var point = await GeocodeAsync(match.VenueCity!, match.Country, cancellationToken);
            if (point is null)
                return null;

            // Başlama saatinin olduğu saat dilimi (UTC); "start_hour/end_hour" tek saatlik dilim döndürür.
            var hour = kickoff.ToString("yyyy-MM-dd'T'HH:00", CultureInfo.InvariantCulture);
            var url = $"{opt.ForecastUrl}?latitude={point.Latitude.ToString(CultureInfo.InvariantCulture)}" +
                      $"&longitude={point.Longitude.ToString(CultureInfo.InvariantCulture)}" +
                      "&hourly=temperature_2m,precipitation,snowfall,weather_code,wind_speed_10m,wind_gusts_10m" +
                      $"&timezone=UTC&start_hour={hour}&end_hour={hour}{ApiKey(opt)}";
            using var doc = JsonDocument.Parse(await http.GetStringAsync(url, cancellationToken));
            var weather = Parse(doc.RootElement, match.VenueCity!, opt);
            if (weather is not null)
                await cache.SetAsync(key, weather, WeatherTtl);

            return weather;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Weather could not be loaded for fixture {FixtureId} ({City}).", match.Id, match.VenueCity);

            return null;
        }
    }

    public async Task<double?> DistanceKmAsync(string fromCity, string toCity, CancellationToken cancellationToken)
    {
        try
        {
            if (await GeocodeAsync(fromCity, "", cancellationToken) is not { } a || await GeocodeAsync(toCity, "", cancellationToken) is not { } b)
                return null;

            return HaversineKm(a.Latitude, a.Longitude, b.Latitude, b.Longitude);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Distance between {From} and {To} could not be calculated.", fromCity, toCity);

            return null;
        }
    }

    /// <summary>
    /// İki koordinat arasındaki kuş uçuşu mesafe (km; Dünya yarıçapı 6371 km).
    /// </summary>
    /// <param name="lat1">Birinci noktanın enlemi.</param>
    /// <param name="lon1">Birinci noktanın boylamı.</param>
    /// <param name="lat2">İkinci noktanın enlemi.</param>
    /// <param name="lon2">İkinci noktanın boylamı.</param>
    /// <returns>Mesafe (km).</returns>
    public static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        static double Rad(double d) => d * Math.PI / 180;
        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);

        return 2 * 6371 * Math.Asin(Math.Sqrt(h));
    }

    private async Task<GeoPoint?> GeocodeAsync(string city, string country, CancellationToken cancellationToken)
    {
        var key = CacheKeys.WeatherGeo(city, country);
        if (await cache.GetAsync<GeoPoint>(key) is { } cached)
            return cached;

        var opt = options.Value;
        var url = $"{opt.GeocodingUrl}?name={Uri.EscapeDataString(city)}&count=10&language=en&format=json{ApiKey(opt)}";
        using var doc = JsonDocument.Parse(await http.GetStringAsync(url, cancellationToken));
        var point = PickPlace(doc.RootElement, country);
        if (point is not null)
            await cache.SetAsync(key, point, GeoTtl);

        return point;
    }

    private static string ApiKey(WeatherOptions opt) =>
        string.IsNullOrWhiteSpace(opt.ApiKey) ? "" : $"&apikey={Uri.EscapeDataString(opt.ApiKey)}";

    // API-Football ülke adları Open-Meteo'dakinden farklı olabilir (England => United Kingdom).
    private static readonly Dictionary<string, string[]> CountryAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["England"] = ["United Kingdom"],
        ["Scotland"] = ["United Kingdom"],
        ["Wales"] = ["United Kingdom"],
        ["Northern-Ireland"] = ["United Kingdom"],
        ["Turkey"] = ["Türkiye", "Turkey"],
        ["USA"] = ["United States"],
        ["Czech-Republic"] = ["Czechia"],
        ["South-Korea"] = ["South Korea"],
    };

    private static GeoPoint? PickPlace(JsonElement root, string country)
    {
        if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array || results.GetArrayLength() == 0)
            return null;

        var names = CountryAliases.TryGetValue(country, out var a) ? a : [country.Replace('-', ' ')];
        var chosen = results.EnumerateArray().FirstOrDefault(r =>
            r.TryGetProperty("country", out var c) && names.Contains(c.GetString(), StringComparer.OrdinalIgnoreCase));
        if (chosen.ValueKind != JsonValueKind.Object)
            chosen = results[0];

        return new GeoPoint(chosen.GetProperty("latitude").GetDouble(), chosen.GetProperty("longitude").GetDouble());
    }

    // hourly.{alan}[0]: tek saatlik dilim istendiği için ilk eleman başlama saatidir.
    public static MatchWeather? Parse(JsonElement root, string city, WeatherOptions opt)
    {
        if (!root.TryGetProperty("hourly", out var hourly) || hourly.ValueKind != JsonValueKind.Object)
            return null;

        double? First(string name) =>
            hourly.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0
            && arr[0].ValueKind == JsonValueKind.Number ? arr[0].GetDouble() : null;

        if (First("temperature_2m") is not { } temp || First("weather_code") is not { } code)
            return null;

        var precipitation = First("precipitation") ?? 0;
        var snowfall = First("snowfall") ?? 0;
        var wind = First("wind_speed_10m") ?? 0;
        var gusts = First("wind_gusts_10m");
        var wmo = (int)code;

        return new MatchWeather(city, Math.Round(temp, 1), Math.Round(precipitation, 1), Math.Round(wind), gusts is { } g ? Math.Round(g) : null,
            wmo, Conditions(temp, precipitation, snowfall, wind, gusts, wmo, opt));
    }

    /*
     * Zorlu koşul: yoğun yağış (eşik mm/sa), kar (kar yağışı veya WMO 71-77/85-86), fırtına (WMO 95-99), sert rüzgâr (ortalama veya hamle eşiği), aşırı sıcak / soğuk. Sis ve hafif yağmur zorlu sayılmaz.
     */
    public static IReadOnlyList<string> Conditions(double temp, double precipitation, double snowfall, double wind, double? gusts, int wmo, WeatherOptions opt)
    {
        var list = new List<string>();
        if (wmo is >= 95 and <= 99)
            list.Add(MatchWeatherConditions.Storm);

        if (snowfall > 0 || wmo is >= 71 and <= 77 or 85 or 86)
            list.Add(MatchWeatherConditions.Snow);
        else if (precipitation >= opt.HeavyRainMm || wmo is 65 or 67 or 82)
            list.Add(MatchWeatherConditions.HeavyRain);

        if (wind >= opt.StrongWindKmh || gusts >= opt.StrongGustKmh)
            list.Add(MatchWeatherConditions.Wind);

        if (temp >= opt.HeatC)
            list.Add(MatchWeatherConditions.Heat);
        else if (temp <= opt.ColdC)
            list.Add(MatchWeatherConditions.Cold);

        return list;
    }
}
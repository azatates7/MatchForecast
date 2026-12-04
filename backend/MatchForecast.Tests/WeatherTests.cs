using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Infrastructure.Weather;
using MatchForecast.Models.Response;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Tests;

// Stat ve hava: stat API-Football fikstüründen, hava Open-Meteo'dan; zorlu koşul prompt'a girer.
public class WeatherTests
{
    private static readonly WeatherOptions Opt = new();

    [Fact]
    public void ParseFixture_ReadsVenue_AndDropsCountrySuffixFromCity()
    {
        var m = ApiFootballOddsProvider.ParseFixture(JsonDocument.Parse("""
            { "fixture": { "id": 5, "date": "2026-11-29T20:00:00+03:00", "status": { "short": "NS" },
                           "venue": { "id": 1, "name": "RAMS Park", "city": "Istanbul, Turkey" } },
              "league": { "name": "Süper Lig", "country": "Turkey" },
              "teams": { "home": { "name": "Galatasaray" }, "away": { "name": "Fenerbahçe" } } }
            """).RootElement);

        Assert.Equal(("RAMS Park", "Istanbul"), (m.VenueName, m.VenueCity));
    }

    [Fact]
    public void Parse_ReadsKickoffHour_AndFlagsSevereConditions()
    {
        var root = JsonDocument.Parse("""
            { "hourly": { "time": ["2026-12-02T19:00"], "temperature_2m": [6.24], "precipitation": [5.2], "snowfall": [0],
                          "weather_code": [63], "wind_speed_10m": [28.4], "wind_gusts_10m": [61] } }
            """).RootElement;

        var w = OpenMeteoWeatherProvider.Parse(root, "Istanbul", Opt)!;

        Assert.Equal(("Istanbul", 6.2, 5.2, 28d, 61d, 63), (w.City, w.Temperature, w.Precipitation, w.WindSpeed, w.WindGusts!.Value, w.WeatherCode));
        Assert.Equal(new[] { MatchWeatherConditions.HeavyRain, MatchWeatherConditions.Wind }, w.Conditions);
        Assert.True(w.Severe);
    }

    [Fact]
    public void Parse_ReturnsNull_WhenHourIsMissing()
    {
        Assert.Null(OpenMeteoWeatherProvider.Parse(JsonDocument.Parse("""{ "hourly": { "temperature_2m": [] } }""").RootElement, "X", Opt));
        Assert.Null(OpenMeteoWeatherProvider.Parse(JsonDocument.Parse("{}").RootElement, "X", Opt));
    }

    [Theory]
    [InlineData(15, 0.5, 0, 10, null, 61, new string[0])]                 // hafif yağmur: zorlu değil
    [InlineData(-1, 1, 0.7, 10, null, 73, new[] { "snow" })]             // kar
    [InlineData(20, 2, 0, 15, null, 95, new[] { "storm" })]              // fırtına
    [InlineData(34, 0, 0, 10, null, 0, new[] { "heat" })]                // aşırı sıcak
    [InlineData(-7, 0, 0, 42, null, 3, new[] { "wind", "cold" })]        // sert rüzgâr + soğuk
    public void Conditions_UseThresholds(double temp, double rain, double snow, double wind, double? gusts, int wmo, string[] expected)
    {
        Assert.Equal(expected, OpenMeteoWeatherProvider.Conditions(temp, rain, snow, wind, gusts, wmo, Opt));
    }

    [Fact]
    public void BuildUser_WritesVenueAndWeather_WithSevereNote()
    {
        var match = new MatchSummary(1, DateTimeOffset.Now, "Süper Lig", "Turkey", "Galatasaray", "Fenerbahce", "NS",
            VenueName: "RAMS Park", VenueCity: "Istanbul");
        var severe = new MatchWeather("Istanbul", 6.2, 5.2, 28, 45, 63, [MatchWeatherConditions.HeavyRain]);
        var calm = severe with { Precipitation = 0, WindGusts = null, Conditions = [] };

        var lines = ForecastPrompt.BuildUser(match, weather: severe).Split('\n', StringSplitOptions.TrimEntries);
        Assert.Contains("Stat: RAMS Park (Istanbul)", lines);
        Assert.Contains("Hava (başlama saatinde): 6,2 °C, yağış 5,2 mm/sa, rüzgâr 28 km/sa (hamle 45); zorlu koşul: yoğun yağmur.", lines);

        Assert.Contains("Hava (başlama saatinde): 6,2 °C, yağış 0 mm/sa, rüzgâr 28 km/sa; zorlu koşul yok.",
            ForecastPrompt.BuildUser(match, weather: calm).Split('\n', StringSplitOptions.TrimEntries));
        Assert.DoesNotContain("Hava", ForecastPrompt.BuildUser(match));
    }
}
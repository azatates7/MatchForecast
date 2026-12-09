using MatchForecast.Api.Options;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace MatchForecast.Tests;

// Yayıncı kanalını elle düzeltme: app_settings "Forecast:BroadcastOverrides:<fikstürId>" = "<kanal>".
public class BroadcastOverrideTests
{
    [Fact]
    public void BroadcastOverrides_BindFromFlatSettingKeys()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Forecast:BroadcastOverrides:1451234"] = " Tabii Spor 1 ",
            ["Forecast:BroadcastOverrides:1451235"] = "",
        }).Build();

        var options = config.GetSection(ForecastOptions.Section).Get<ForecastOptions>()!;

        Assert.Equal("Tabii Spor 1", options.BroadcastFor(1451234));
        Assert.Null(options.BroadcastFor(1451235)); // boş değer: araştırmanın bulduğu kalır
        Assert.Null(options.BroadcastFor(999));
    }
}
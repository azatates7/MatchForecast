using System.Text.Json.Serialization;

namespace MatchForecast.Models.Common;

// JSON'da sayı yerine ad olarak yazılır ("TotalGoals"); frontend ve Redis'teki kayıt okunabilir kalır.
[JsonConverter(typeof(JsonStringEnumConverter<StatMetric>))]
public enum StatMetric
{
    HomeGoals,
    AwayGoals,
    TotalGoals,
    FirstHalfGoals,
    Corners,
    YellowCards,
    RedCards,
    // Toplam gol beklentisinden ilk yarı beklentisi çıkarılarak hesaplanır (modelden ayrıca istenmez).
    SecondHalfGoals,
    // Maçta verilecek penaltı sayısı (iki takım); tek çizgi (0.5) "Olur/Olmaz" olarak okunur.
    Penalties
}
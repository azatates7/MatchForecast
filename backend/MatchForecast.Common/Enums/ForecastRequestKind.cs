namespace MatchForecast.Common.Enums;

/*
 * Tahmin işlem kaydının (forecast_requests.kind) türü. Ayrı bir tablo yoktur: değer aynı satırda, adıyla ("Generated",
 * "View") tutulur; SQL'de okunur kalır ve üyelerin sırası değişse bile eski satırlar bozulmaz. Değerler sabittir:
 * yeni tür eklenirse sona, yeni numarayla eklenir.
 */
public enum ForecastRequestKind
{
    // Tahmin üretimi: kullanıcı isteği, gece işi, maç öncesi yenileme, ön ısıtma.
    Generated = 1,

    // Kullanıcının / misafirin önbellekten aldığı hazır tahmin (işlerin okumaları kaydedilmez).
    View = 2,

    // İkinci yarı analizinin üretimi (devre arasında, maç başına bir kez).
    SecondHalf = 3
}
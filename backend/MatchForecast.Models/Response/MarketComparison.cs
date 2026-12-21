namespace MatchForecast.Models.Response;

/*
 * Model ile bahis piyasasının karşılaştırması (oran harmanlama). Misafir dışında herkese gösterilir (misafire forecast.market yetkisiyle) ve tahmin seçimini değiştirmez: harmanlanmış olasılık önce isabet raporunda izlenecek.
 * Bookmakers: oranı alınan bahis şirketi sayısı. MarketWeightPercent: harmandaki piyasa payı (Forecast:MarketWeight).
 */
public sealed record MarketComparison(int Bookmakers, int MarketWeightPercent, IReadOnlyList<MarketLine> Lines, IReadOnlyList<OddsMove>? Movement = null);

/// <summary>
/// Maç öncesi yenilemede (resmi 11 sonrası) ortalama oranın ilk tahmindeki değerden hareketi. Key: MarketLine.Key; From ilk görülen ortalama oran, To güncel; FromAt ilk oranın alındığı an.
/// </summary>
public sealed record OddsMove(string Key, double From, double To, DateTimeOffset FromAt);

/// <param name="Key">home, draw, away, over25, bttsYes</param>
/// <param name="Model">Modelin olasılığı (%)</param>
/// <param name="Market">Piyasa olasılığı (%); bahis şirketi marjı çıkarılmış, şirketlerin ortalaması</param>
/// <param name="Blended">Ağırlıklı ortalama (%)</param>
/// <param name="AverageOdd">Şirketlerin ortalama oranı (gösterim için)</param>
public sealed record MarketLine(string Key, int Model, int Market, int Blended, double AverageOdd);
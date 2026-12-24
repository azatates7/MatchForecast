using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * 1 / X / 2 olasılıklarının belirsizlik aralığı (yaklaşık %80): gol beklentileri hata payı kadar iki yöne kaydırılıp olasılıklar yeniden hesaplanır.
 * Temel hata payı ölçüldü: beş ligde aynı maçın beklentisi verinin iki ayrı yarısından hesaplanınca takım başına fark yaklaşık %8; modelin payıyla 0,10 alınır.
 * Bilgi eksikse pay büyür (resmi 11 yok, kupa hesabı, sezon verisi yok); bu ekler ölçülmüş değil, temkinli tahmindir.
 */
public static class ForecastRanges
{
    public const string NoOfficialLineup = "NoOfficialLineup";
    public const string CupEstimate = "CupEstimate";
    public const string NoSeasonData = "NoSeasonData";

    private const double BaseError = 0.10;
    // %80 aralık: normal dağılımda 1,28 standart sapma; hata iki takıma eşit paylaştırılır.
    private const double Shift = 1.28 / 1.4142;

    /// <summary>
    /// Olasılıkların aralığı.
    /// </summary>
    /// <param name="home">Ev sahibinin gol beklentisi.</param>
    /// <param name="away">Deplasman takımının gol beklentisi.</param>
    /// <param name="rho">Skor tablosu düzeltmesi.</param>
    /// <param name="source">Veriye dayalı beklentinin kaynağı (GoalBaselineSource); hesaplanamadıysa null.</param>
    /// <param name="officialLineups">İki takımın resmi 11'i açıklandı mı.</param>
    /// <returns>Aralık ve onu genişleten nedenler.</returns>
    public static ForecastRange Of(double home, double away, double rho, string? source, bool officialLineups)
    {
        var reasons = new List<string>();
        var error = BaseError;
        if (!officialLineups)
        {
            reasons.Add(NoOfficialLineup);
            error += 0.04;
        }

        if (source is null)
        {
            reasons.Add(NoSeasonData);
            error += 0.12;
        }
        else if (source == GoalBaselineSource.Cup)
        {
            reasons.Add(CupEstimate);
            error += 0.06;
        }

        var up = Math.Exp(error * Shift);
        var all = new[] { (up, 1 / up), (1 / up, up), (up, up), (1 / up, 1 / up), (1.0, 1.0) }
            .Select(f => PlayerImpacts.Percents(home * f.Item1, away * f.Item2, rho)).ToList();

        return new ForecastRange(new OutcomePercents(all.Min(x => x.Home), all.Min(x => x.Draw), all.Min(x => x.Away)),
            new OutcomePercents(all.Max(x => x.Home), all.Max(x => x.Draw), all.Max(x => x.Away)),
            error <= 0.11 ? InsightLevels.Low : error <= 0.17 ? InsightLevels.Medium : InsightLevels.High, reasons);
    }
}

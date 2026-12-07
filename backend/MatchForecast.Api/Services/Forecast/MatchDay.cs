using MatchForecast.Common;

namespace MatchForecast.Api.Services.Forecast;

/*
 * "Maç günü" bir saat önce başlar: gece analizi 23:45'te ertesi günün maçlarını hazırlar. Bu işin araması maç günü
 * araması sayılır (ön bilgi değil; önbellek bütün günü kapsar) ve seçtiği maçlar ertesi günün "popüler maçları" olur.
 * - Hedef gün (DailyForecastJob): şimdi + Lead'in tarihi. 23:00'ten önceki çalışma (elle "Eksikleri tamamla" dahil) bugünü,
 *   sonraki ertesi günü hazırlar.
 * - Seçim kaydı (JobRunStore.LatestPickedAsync): bir günün seçimi, o günün 00:00'ından Lead önce başlayan pencerede
 *   (ör. 8 Aralık için 7 Aralık 23:00 – 8 Aralık 23:00) başlayan son çalışmadır. Böylece 23:45 çalışması bugünün listesine
 *   dokunmaz; bugünün seçimi ve önbelleği 00:00'a kadar olduğu gibi kalır.
 * - Eksik oyuncu araması (GeminiAbsenceResearcher): maçın günü, şimdi + Lead'in günü ise maç günü araması yapılır.
 */
public static class MatchDay
{
    public static readonly TimeSpan Lead = TimeSpan.FromHours(1);

    // İstanbul saatine göre hazırlanacak gün.
    public static DateOnly Target(DateTimeOffset istanbulNow) => DateOnly.FromDateTime(istanbulNow.Add(Lead).DateTime);

    public static DateOnly Target() => Target(IstanbulTime.Now);

    // Günün seçimini yazan çalışmaların başlama aralığı (İstanbul yerel saati, [from, to)).
    public static (DateTime From, DateTime To) RunWindow(DateOnly day)
    {
        var from = day.ToDateTime(TimeOnly.MinValue) - Lead;
        return (from, from.AddDays(1));
    }
}
namespace MatchForecast.Common.Extensions;

/*
 * Saat tek yerden alınır: TimeProvider (DI'da TimeProvider.System; testlerde FakeTimeProvider ile ileri / geri alınabilir).
 * Uygulamanın "gün" kavramı İstanbul saatine göredir (IstanbulTime); bu uzantılar TimeProvider'dan İstanbul saatini verir.
 * Not: GetLocalNow() sunucunun saat dilimidir (Docker imajında TZ=Europe/Istanbul) ve eski DateTime.Now ile aynı değeri
 * verir; veritabanına yazılan yerel saatler (CreatedAt, UpdatedAt vb.) bu yüzden GetLocalNow().DateTime ile üretilir.
 */
public static class TimeProviderExtensions
{
    // Şu an, İstanbul saatiyle.
    public static DateTimeOffset GetIstanbulNow(this TimeProvider clock) =>
        TimeZoneInfo.ConvertTime(clock.GetUtcNow(), IstanbulTime.Zone);

    // Bugünün tarihi, İstanbul saatiyle.
    public static DateOnly GetIstanbulToday(this TimeProvider clock) =>
        DateOnly.FromDateTime(clock.GetIstanbulNow().DateTime);
}
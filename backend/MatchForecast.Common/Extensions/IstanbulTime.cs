namespace MatchForecast.Common.Extensions;

/*
 * Uygulamanın "gün" kavramı İstanbul saatine göredir (maç listesi, misafirin bugünü, günlük maç limiti, gece analizi).
 * Sunucunun saat dilimine güvenilmez: Docker imajında TZ=Europe/Istanbul olsa da testler ve yerel geliştirme farklı olabilir.
 */
public static class IstanbulTime
{
    public const string ZoneId = "Europe/Istanbul";

    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(ZoneId);

    // Şu an, İstanbul saatiyle (sistem saati). Uygulama kodu DI'daki TimeProvider'ı kullanır: clock.GetIstanbulNow(); bu özellik yalnızca TimeProvider'ın bulunmadığı yerler (testler, statik varsayılanlar) için kalır.
    public static DateTimeOffset Now => TimeProvider.System.GetIstanbulNow();

    // Bugünün tarihi, İstanbul saatiyle.
    public static DateOnly Today =>
        DateOnly.FromDateTime(Now.DateTime);

    // Bir anın İstanbul saatine göre tarihi (ör. 23:30 TSİ başlayan maç o günündür, ertesi günün değil).
    public static DateOnly LocalDate(DateTimeOffset moment) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, Zone).DateTime);

    // Veritabanındaki İstanbul saati (ör. forecasts.kickoff) => an.
    public static DateTimeOffset FromLocal(DateTime local) =>
        new(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), Zone.GetUtcOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified)));
}
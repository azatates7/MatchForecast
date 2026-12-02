namespace MatchForecast.Data.Entity;

/*
 * Tahmin işlem kaydı: her tahmin ÜRETİMİ bir satır (önbellekten okuma değil). Kullanıcı isteği, gece işi ve maç öncesi yenileme dahil; toplu işlerde her maç ayrı satırdır.
 * - UniqueNumber: 1'den başlayan, her üretimde artan numara (Postgres identity; veritabanı verir, paralel yazmada çakışmaz).
 *   Hata alıp geri alınan yazımın numarası tekrar kullanılmaz: numaralarda boşluk olabilir, sıra hep artandır.
 * - UniqueId: üretim anında uygulamanın verdiği UUIDv7. Kafka mesajıyla taşınır; aynı mesaj iki kez işlenirse (at-least-once)
 *   tekil indeks sayesinde ikinci kayıt oluşmaz.
 * - RequestedAt: işlem tarihi; InitiatedBy: kullanıcı adı ya da iş adı (ForecastInitiators).
 * - MatchStartDate: maçın başlama zamanı; MatchResultScore: maç bitince "ev-dep" (ResultSettlementWorker doldurur),
 *   iptal/ertelemede durum kodu (ör. "PST"); o zamana kadar null.
 * Zamanlar diğer tablolar gibi DB'de UTC, entity'de İstanbul saatidir.
 */
public sealed class ForecastRequest
{
    public long UniqueNumber { get; set; }
    public Guid UniqueId { get; set; }
    public DateTime RequestedAt { get; set; }
    public string InitiatedBy { get; set; } = ForecastInitiators.System;
    public int FixtureId { get; set; }
    public DateTime MatchStartDate { get; set; }
    public string? MatchResultScore { get; set; }
}

/// <summary>İnsan dışındaki başlatanlar; kullanıcı isteğinde kullanıcı adı yazılır.</summary>
public static class ForecastInitiators
{
    public const string Scheduler = "scheduler";
    public const string PreMatch = "pre-match";
    public const string Prewarm = "prewarm";
    public const string System = "system";
}
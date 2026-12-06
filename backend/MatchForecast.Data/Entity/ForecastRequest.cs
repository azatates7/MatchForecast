using MatchForecast.Common.Enums;

namespace MatchForecast.Data.Entity;

/*
 * Tahmin işlem kaydı, 30 gün tutulur (ForecastRequestRetentionWorker). Kind (ForecastRequestKind, MatchForecast.Common):
 * - Generated: tahmin ÜRETİMİ (kullanıcı isteği, gece işi, maç öncesi yenileme, ön ısıtma); toplu işlerde her maç ayrı satır.
 * - View: kullanıcının (veya misafirin) önbellekten aldığı hazır tahmin. İşlerin önbellek okuması kaydedilmez.
 * - UniqueNumber: 1'den başlayan, her satırda (üretim ya da görüntüleme) artan numara (Postgres identity; veritabanı verir, paralel yazmada çakışmaz).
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
    public ForecastRequestKind Kind { get; set; } = ForecastRequestKind.Generated;
}

/// <summary>İnsan dışındaki başlatanlar; kullanıcı isteğinde kullanıcı adı yazılır.</summary>
public static class ForecastInitiators
{
    public const string Scheduler = "scheduler";
    public const string PreMatch = "pre-match";
    // Kaldırılan girişte ısıtmanın eski kayıtları için (artık yeni kayıt yazılmaz; gece işi Süper Lig maçlarını doldurur).
    public const string Prewarm = "prewarm";
    public const string System = "system";
    // Devre arasında ikinci yarı analizini üreten, admin panelinden elle başlatılan iş (HalfTimeAnalysisJob).
    public const string HalfTime = "half-time";

    // Gece işi: zamanlayıcıyla "scheduler", elle çalıştırıldıysa "scheduler:kullanıcı" (kim başlattığı görünür, iş olduğu da).
    public static string SchedulerRun(string? triggeredBy) =>
        string.IsNullOrWhiteSpace(triggeredBy) ? Scheduler : $"{Scheduler}:{triggeredBy.Trim()}";

    // İşlerin başlattığı okumalar görüntüleme sayılmaz (yalnızca üretimleri kaydedilir).
    public static bool IsJob(string? initiatedBy) =>
        initiatedBy is null or PreMatch or Prewarm or System or HalfTime || initiatedBy == Scheduler || initiatedBy.StartsWith(Scheduler + ":", StringComparison.Ordinal);
}
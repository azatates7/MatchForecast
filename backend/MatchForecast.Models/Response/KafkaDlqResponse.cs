namespace MatchForecast.Models.Response;

/// <summary>
/// Mesaj kuyruğu DLQ'su (kalıcı olarak işlenemeyen tahmin mesajları) raporu; Broker: "Kafka" ya da "RabbitMQ" (hangisi açıksa). Enabled=false: kuyruk kapalı, liste boş.
/// Topic: Kafka'da DLQ topic'i, RabbitMQ'da DLQ kuyruğu.
/// Total: DLQ'da saklanan mesaj sayısı (panelden silinenler hariç); Pending: henüz yeniden işlenmemiş olanlar. Messages en yeni önce, en fazla MaxMessages kadar (Truncated=true ise daha eski kayıtlar listede yok).
/// </summary>
public sealed record KafkaDlqReportResponse(
    bool Enabled,
    string Topic,
    int Total,
    int Pending,
    bool Truncated,
    IReadOnlyList<KafkaDlqMessageResponse> Messages,
    string Broker = "Kafka");

/// <summary>
/// DLQ'daki tek mesaj. Kafka'da Partition/Offset mesajın yeri; RabbitMQ'da Partition 0, Offset DLQ kaydının kimliği (dlq-id başlığı). Match/Kickoff mesaj gövdesinden okunur (gövde bozuksa null; Preview ilk karakterleri gösterir).
/// Error: consumer'ın eklediği hata nedeni. ReplayedAt: panelden yeniden işlendiği an (işlenmediyse null).
/// </summary>
public sealed record KafkaDlqMessageResponse(
    int Partition,
    long Offset,
    DateTimeOffset Timestamp,
    int FixtureId,
    string? Match,
    DateTimeOffset? Kickoff,
    string? Error,
    string? Preview,
    DateTimeOffset? ReplayedAt);

/// <summary>
/// "Tümünü sil" sonucu: Kafka'dan kalıcı olarak silinen kayıt sayısı.
/// </summary>
public sealed record KafkaDlqPurgeResponse(int Deleted);

/// <summary>
/// Yeniden işleme sonucu: ana topic'e geri gönderilen, zaten işlenmiş olduğu için atlanan ve gönderilemeyen mesaj sayıları.
/// </summary>
public sealed record KafkaDlqReplayResponse(int Replayed, int Skipped, int Failed);

/// <summary>
/// Test hatası gönderme sonucu: bozuk test mesajının yazıldığı kuyruk / topic; tüketici birkaç saniye içinde onu hata nedeniyle DLQ'ya taşır.
/// </summary>
public sealed record DlqTestResponse(string Broker, string Destination);
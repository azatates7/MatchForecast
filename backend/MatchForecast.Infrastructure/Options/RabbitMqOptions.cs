namespace MatchForecast.Infrastructure.Options;

/*
 * RabbitMQ ayarları (Kafka'ya alternatif mesaj kuyruğu). Enabled=false (varsayılan) iken RabbitMQ hiç kullanılmaz.
 * Kafka:Enabled ile RabbitMq:Enabled aynı anda açık olamaz (açılışta doğrulanır); geçiş için biri kapatılıp diğeri açılır ve uygulama yeniden başlatılır. İkisi de kapalıyken tahminler doğrudan veritabanına yazılır.
 * - Queue: üretilen / görüntülenen her tahmin mesajı bu kuyruğa yazılır; RabbitMqPersistenceConsumer okuyup veritabanına kaydeder.
 * - DlqQueue: kalıcı olarak işlenemeyen mesajlar (bozuk gövde, tekrar denemelere rağmen DB hatası) hata nedeniyle buraya taşınır; yönetim panelindeki DLQ sekmesi bu kuyruğu gösterir.
 * - PublishTimeoutMs: yayıncı bu sürede broker onayı alamazsa vazgeçer ve tahmin doğrudan veritabanına yazılır (fallback).
 * - Prefetch: tüketicinin onaylamadan aynı anda alabileceği mesaj sayısı.
 */
public sealed class RabbitMqOptions
{
    public const string Section = "RabbitMq";

    public bool Enabled { get; set; }

    // Docker ağı içinde "rabbitmq", yerelde "localhost".
    public string HostName { get; set; } = "localhost";

    public int Port { get; set; } = 5672;

    public string UserName { get; set; } = "guest";

    public string Password { get; set; } = "guest";

    public string VirtualHost { get; set; } = "/";

    public string Queue { get; set; } = "matchforecast.forecast.generated";

    public string DlqQueue { get; set; } = "matchforecast.forecast.generated.dlq";

    public int Prefetch { get; set; } = 10;

    public int PublishTimeoutMs { get; set; } = 5000;

    // Tüketicide DB yazımı bu kadar denenir (denemeler arası 2 sn, 4 sn, ...); sonra mesaj DLQ'ya gider.
    public int MaxPersistAttempts { get; set; } = 3;
}
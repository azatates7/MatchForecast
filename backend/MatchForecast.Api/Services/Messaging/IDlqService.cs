using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Messaging;

/*
 * Yönetim panelindeki DLQ sekmesinin sözleşmesi; açık mesaj kuyruğuna göre KafkaDlqService ya da RabbitMqDlqService (DI seçer).
 * Kayıt kimliği (partition, offset): Kafka'da mesajın yeri; RabbitMQ'da partition 0, offset DLQ kaydının kimliği.
 */
public interface IDlqService
{
    Task<KafkaDlqReportResponse> GetReportAsync(CancellationToken cancellationToken);

    Task<KafkaDlqReplayResponse> ReplayAsync(int partition, long offset, CancellationToken cancellationToken);

    Task<KafkaDlqReplayResponse> ReplayAllAsync(CancellationToken cancellationToken);

    Task DismissAsync(int partition, long offset);

    Task<int> PurgeAsync(CancellationToken cancellationToken);

    // Bilerek bozuk (maç bilgisi olmayan) bir test mesajını ana kuyruğa / topic'e yazar; tüketici onu kaydedemez ve hata nedeniyle DLQ'ya taşır. Uçtan uca DLQ akışını denemek için.
    Task<DlqTestResponse> SendTestAsync(CancellationToken cancellationToken);
}
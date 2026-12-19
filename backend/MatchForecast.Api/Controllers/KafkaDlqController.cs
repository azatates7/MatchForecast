using MatchForecast.Api.Services.Messaging;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;

namespace MatchForecast.Api.Controllers;

/*
 * Mesaj kuyruğu DLQ yönetimi (yönetim paneli, kafka.manage yetkisi; Admin örtük olarak sahip). Açık kuyruğa göre Kafka ya da RabbitMQ (IDlqService); rapordaki Broker hangisi olduğunu söyler.
 * RabbitMQ'da partition 0, offset DLQ kaydının kimliğidir; "sil" kaydı kalıcı olarak kaldırır.
 * - GET: DLQ'daki son kayıtlar (en yeni önce) ve hata nedenleri. Okuma hiçbir offset'i değiştirmez.
 * - POST {partition}/{offset}/replay: tek kaydı ana topic'e geri gönderir (yeniden işlenir).
 * - POST replay-all: listedeki, henüz yeniden işlenmemiş tüm kayıtları geri gönderir.
 * - DELETE {partition}/{offset}: tek kaydı listeden kaldırır (Kafka tek mesaj silmez; saklama süresi dolunca silinir).
 * - DELETE: DLQ'daki tüm kayıtları Kafka'dan kalıcı olarak siler.
 * - POST test: bilerek bozuk bir test mesajını ana kuyruğa yazar; tüketici birkaç saniye içinde hata nedeniyle DLQ'ya taşır (uçtan uca deneme).
 * Kuyruk kapalıysa GET Enabled=false döner, diğer uçlar 409.
 */
[ApiController]
[Route("api/admin/kafka/dlq")]
[RequirePermission(PermissionKeys.KafkaManage)]
public sealed class KafkaDlqController(IDlqService dlq) : ControllerBase
{
    [HttpGet]
    public Task<KafkaDlqReportResponse> Get(CancellationToken cancellationToken) => dlq.GetReportAsync(cancellationToken);

    [HttpPost("{partition:int}/{offset:long}/replay")]
    public Task<KafkaDlqReplayResponse> Replay(int partition, long offset, CancellationToken cancellationToken) => dlq.ReplayAsync(partition, offset, cancellationToken);

    [HttpPost("replay-all")]
    public Task<KafkaDlqReplayResponse> ReplayAll(CancellationToken cancellationToken) => dlq.ReplayAllAsync(cancellationToken);

    [HttpDelete("{partition:int}/{offset:long}")]
    public async Task<IActionResult> Dismiss(int partition, long offset)
    {
        await dlq.DismissAsync(partition, offset);
        
        return NoContent();
    }

    [HttpPost("test")]
    public Task<DlqTestResponse> SendTest(CancellationToken cancellationToken) => dlq.SendTestAsync(cancellationToken);

    [HttpDelete]
    public async Task<KafkaDlqPurgeResponse> Purge(CancellationToken cancellationToken) => new(await dlq.PurgeAsync(cancellationToken));
}
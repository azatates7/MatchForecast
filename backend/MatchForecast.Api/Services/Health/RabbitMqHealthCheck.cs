using MatchForecast.Infrastructure.RabbitMq;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MatchForecast.Api.Services.Health;

/*
 * Kafka gibi RabbitMQ da kritik değil: ulaşılamazsa tahminler doğrudan veritabanına yazılır (yayıncı fallback'i). Bu yüzden Unhealthy değil Degraded sayılır; fallback sessizce çalışırken sorun /healthz/ready'de ve sağlık maillerinde görünür.
 * Uygulamanın tek bağlantısı kullanılır (kopmuşsa yeniden açılmayı dener).
 */
public sealed class RabbitMqHealthCheck(RabbitMqConnection rabbit) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var connection = await rabbit.GetConnectionAsync(cancellationToken);

            return connection.IsOpen
                ? HealthCheckResult.Healthy($"{connection.Endpoint.HostName}:{connection.Endpoint.Port}")
                : HealthCheckResult.Degraded("RabbitMQ bağlantısı kapalı; tahminler doğrudan veritabanına yazılıyor.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Degraded("RabbitMQ'ya ulaşılamıyor; tahminler doğrudan veritabanına yazılıyor.", ex);
        }
    }
}
using System.Diagnostics;
using System.Reflection;
using System.Text;
using MatchForecast.Infrastructure.Options;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;

namespace MatchForecast.Infrastructure.Email;

/*
 * Uygulama her başladığında yöneticiye "uygulama başlatıldı" maili gönderir.
 *
 * Neden ApplicationStarted beklenir ? Hosted service'ler Kestrel portu dinlemeye başlamadan önce çalışır. Mail hemen
 * atılsaydı, port çakışması gibi bir nedenle uygulama başlarken çökse bile "başlatıldı" maili gitmiş olurdu.
 * ApplicationStarted, sunucu istek kabul etmeye hazır olduğunda tetiklenir; ayrıca dinlenen adresler (URL) o anda bellidir.
 *
 * Gönderim hatası uygulamayı durdurmaz, sadece loglanır: SMTP sorunu yüzünden API'nin kapanması istenmez.
 * Mail EmailErrorNotifier'ın kuyruğuna değil doğrudan IEmailSender'a gider; o kuyruk hata bildirimleri ve throttle için.
 *
 * TraceId: açılış "app.startup" izi olarak kaydedilir (OpenTelemetry açıksa Grafana → Explore → Traces'te bulunur) ve aynı
 * değer mailde ve log satırında yer alır; hata maillerindeki TraceId gibi log dosyasında aranabilir. OTel kapalıyken iz
 * oluşmaz, yalnızca rastgele bir kimlik üretilip mail ve log ile eşleştirilir.
 */
public sealed class StartupNotificationService(
    IEmailSender emailSender,
    IOptions<SmtpOptions> smtpOptions,
    IOptions<AiOptions> aiOptions,
    IHostApplicationLifetime lifetime,
    IHostEnvironment environment,
    IServer server,
    ILogger<StartupNotificationService> logger) : BackgroundService
{
    // Api'deki AppMetrics.Source ile aynı ad ("MatchForecast"); Telemetry bu adı dinler. Infrastructure Api'ye bağlanmadığı için ayrı örnek.
    private static readonly ActivitySource Source = new("MatchForecast");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opt = smtpOptions.Value;
        if (!opt.Enabled || !opt.SendStartupNotification)
            return;

        // ApplicationStarted bir CancellationToken; tetiklenmesini Task'a çevirip bekliyoruz. Uygulama o ana kadar kapanırsa iptal edilir.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
        using (stoppingToken.Register(() => started.TrySetCanceled(stoppingToken)))
        {
            await started.Task;
        }

        using var activity = Source.StartActivity("app.startup", ActivityKind.Internal);
        var traceId = activity?.TraceId.ToString() ?? ActivityTraceId.CreateRandom().ToString();
        try
        {
            var subject = $"[MatchForecast][{environment.EnvironmentName}] Uygulama başlatıldı - {Environment.MachineName}";
            await emailSender.SendAsync(opt.AdminEmails, subject, BuildBody(traceId), isHtml: false, stoppingToken);
            logger.LogInformation("Startup notification e-mail sent to admin. TraceId: {TraceId}", traceId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            logger.LogError(ex, "Startup notification e-mail could not be sent. Host: {Host}:{Port}, TraceId: {TraceId}", opt.Host, opt.Port, traceId);
        }
    }

    private string BuildBody(string traceId)
    {
        // Testlerde (TestServer) adres özelliği olmayabilir; null ise "(bilinmiyor)" yazılır.
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "(bilinmiyor)";

        var sb = new StringBuilder();
        sb.AppendLine("MatchForecast API başlatıldı ve istek kabul etmeye hazır.");
        sb.AppendLine();
        sb.AppendLine($"Zaman       : {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Ortam       : {environment.EnvironmentName}");
        sb.AppendLine($"Sunucu      : {Environment.MachineName}");
        sb.AppendLine($"Adresler    : {(addresses is { Count: > 0 } ? string.Join(", ", addresses) : "(bilinmiyor)")}");
        sb.AppendLine($"Sürüm       : {version}");
        sb.AppendLine($"AI sağlayıcı: {aiOptions.Value.Provider}");
        sb.AppendLine($".NET        : {Environment.Version}");
        sb.AppendLine($"TraceId     : {traceId}");

        return sb.ToString();
    }
}
using System.Diagnostics;
using Hangfire.Server;

namespace MatchForecast.Api.Observability;

/*
 * Her Hangfire işi ayrı bir trace olarak görünür ("job DailyForecastJob.RunAsync"): işin içindeki HTTP (Gemini, API-Football),
 * SQL ve Redis çağrıları bu izin altında toplanır. Süre ve sonuç mf.job.duration metriğine de yazılır.
 * Hangfire'a GlobalConfiguration üzerinden eklenir (Telemetry / Program.cs, c.UseFilter). OTel kapalıyken StartActivity
 * null döner (dinleyen yok); süre metriği yine kaydedilir ama dışarı gönderilmez.
 */
public sealed class TelemetryJobFilter : IServerFilter
{
    private const string ActivityKey = "otel.activity";
    private const string StartedKey = "otel.started";

    public void OnPerforming(PerformingContext context)
    {
        // Yeni kök iz: worker iş parçacığında önceki işten kalmış bir Activity'ye bağlanmasın.
        var activity = AppMetrics.Source.StartActivity(ActivityKind.Internal, parentContext: default, name: $"job {JobName(context)}");
        activity?.SetTag("hangfire.job.id", context.BackgroundJob.Id);
        activity?.SetTag("hangfire.job.type", context.BackgroundJob.Job.Type.Name);
        context.Items[ActivityKey] = activity;
        context.Items[StartedKey] = Stopwatch.GetTimestamp();
    }

    public void OnPerformed(PerformedContext context)
    {
        var failed = context.Exception is not null && !context.ExceptionHandled;
        if (context.Items.TryGetValue(StartedKey, out var started) && started is long timestamp)
            AppMetrics.JobFinished(context.BackgroundJob.Job.Type.Name, !failed, Stopwatch.GetElapsedTime(timestamp));

        if (context.Items.TryGetValue(ActivityKey, out var value) && value is Activity activity)
        {
            if (failed)
            {
                activity.SetStatus(ActivityStatusCode.Error, context.Exception!.Message);
                activity.AddException(context.Exception);
            }

            activity.Dispose();
        }
    }

    private static string JobName(PerformContext context) =>
        $"{context.BackgroundJob.Job.Type.Name}.{context.BackgroundJob.Job.Method.Name}";
}
using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace TaxVision.Notification.Application.PlatformOps;

/// <summary>Sección <c>PlatformOpsAlerts</c>: umbrales técnicos de las alertas de operación (no son de negocio).</summary>
public sealed class PlatformOpsAlertOptions
{
    public const string SectionName = "PlatformOpsAlerts";

    public bool Enabled { get; set; } = true;

    /// <summary>Gateway que agrega la mensajería y los jobs de la flota (<c>/platform/system/*</c>).</summary>
    public string GatewayBaseUrl { get; set; } = "http://localhost:5047";

    public int IntervalMinutes { get; set; } = 5;

    public int OutboxAgeMinutes { get; set; } = 15;

    public int JobConsecutiveFailures { get; set; } = 3;

    /// <summary>Como mucho una alerta por servicio y problema en esta ventana.</summary>
    public int ThrottleMinutes { get; set; } = 60;
}

public static class PlatformOpsProblems
{
    public const string OutboxStale = "outbox_stale";
    public const string DeadLetters = "dead_letters";
    public const string JobFailing = "job_failing";
}

/// <summary>
/// Una alerta de operación para los operadores. <c>AlertId</c> sale del servicio, el problema y la ventana: si el
/// candado de Redis falla, el registro de envíos igual deduplica por destinatario.
/// </summary>
public sealed record RaisePlatformOpsAlert(
    Guid TenantId,
    Guid AlertId,
    string Service,
    string Problem,
    string? Job,
    int Count,
    long? AgeSeconds,
    DateTime DetectedAtUtc,
    string CorrelationId
);

/// <summary>Lo que devuelve el Gateway: solo metadatos (tipo, conteo y antigüedad).</summary>
public sealed record PlatformStatus(
    IReadOnlyList<PlatformServiceMessaging> Services,
    IReadOnlyList<JobRunSnapshot> Jobs
);

public sealed record PlatformServiceMessaging(string Service, string State, MessagingStatusResponse? Status);

public interface IPlatformStatusClient
{
    /// <summary>Null si el Gateway no respondió.</summary>
    Task<PlatformStatus?> ReadAsync(CancellationToken ct);
}

public interface IPlatformOpsAlertThrottle
{
    /// <summary>True si nadie avisó de este servicio y problema dentro de la ventana.</summary>
    Task<bool> TryAcquireAsync(string service, string problem, TimeSpan window, CancellationToken ct);

    Task ReleaseAsync(string service, string problem, CancellationToken ct);
}

public static class PlatformOpsAlertRules
{
    public static IReadOnlyList<RaisePlatformOpsAlert> Evaluate(
        PlatformStatus status,
        PlatformOpsAlertOptions options,
        DateTimeOffset now
    )
    {
        var window = Window(options);
        var correlation = $"ops-alert-{now.UtcDateTime:yyyyMMddHHmm}";
        var alerts = new List<RaisePlatformOpsAlert>();

        foreach (var service in status.Services)
        {
            if (service.Status is not { } messaging)
                continue;
            if (messaging.Outbox.OldestAgeSeconds is { } age && age >= options.OutboxAgeMinutes * 60L)
                alerts.Add(Alert(service.Service, PlatformOpsProblems.OutboxStale, null, messaging.Outbox.Count, age));
            if (messaging.DeadLetters.Count > 0)
                alerts.Add(
                    Alert(
                        service.Service,
                        PlatformOpsProblems.DeadLetters,
                        null,
                        messaging.DeadLetters.Count,
                        messaging.DeadLetters.OldestAgeSeconds
                    )
                );
        }

        // Un aviso por servicio: el job con más fallos seguidos.
        foreach (
            var job in status
                .Jobs.Where(j => j.ConsecutiveFailures >= Math.Max(1, options.JobConsecutiveFailures))
                .GroupBy(j => j.Service, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(j => j.ConsecutiveFailures).First())
        )
            alerts.Add(Alert(job.Service, PlatformOpsProblems.JobFailing, job.Job, job.ConsecutiveFailures, null));

        return alerts;

        RaisePlatformOpsAlert Alert(string service, string problem, string? job, int count, long? age) =>
            new(
                PlatformTenant.Id,
                AlertId(service, problem, now, window),
                service,
                problem,
                job,
                count,
                age,
                now.UtcDateTime,
                correlation
            );
    }

    public static TimeSpan Window(PlatformOpsAlertOptions options) =>
        TimeSpan.FromMinutes(Math.Max(1, options.ThrottleMinutes));

    private static Guid AlertId(string service, string problem, DateTimeOffset now, TimeSpan window)
    {
        var bucket = now.UtcTicks / window.Ticks;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"platform-ops|{service}|{problem}|{bucket}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}

/// <summary>
/// Una vuelta del monitor: lee el estado del Gateway, aplica los umbrales y despacha cada alerta (una unidad por
/// alerta, con su transacción). Si el despacho falla, libera la ventana para que la vuelta siguiente lo reintente.
/// </summary>
public sealed class PlatformOpsAlertSweep(
    IPlatformStatusClient status,
    IPlatformOpsAlertThrottle throttle,
    Func<RaisePlatformOpsAlert, CancellationToken, Task> raise,
    IOptions<PlatformOpsAlertOptions> options,
    TimeProvider clock,
    ILogger<PlatformOpsAlertSweep> logger
)
{
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var current = await status.ReadAsync(ct);
        if (current is null)
        {
            logger.LogWarning("The Gateway did not return the system status; no ops alerts this round.");
            return 0;
        }

        var settings = options.Value;
        var sent = 0;
        foreach (var alert in PlatformOpsAlertRules.Evaluate(current, settings, clock.GetUtcNow()))
        {
            if (
                !await throttle.TryAcquireAsync(
                    alert.Service,
                    alert.Problem,
                    PlatformOpsAlertRules.Window(settings),
                    ct
                )
            )
                continue;
            try
            {
                await raise(alert, ct);
                sent++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await throttle.ReleaseAsync(alert.Service, alert.Problem, ct);
                logger.LogError(
                    ex,
                    "Ops alert {Problem} for {Service} could not be sent.",
                    alert.Problem,
                    alert.Service
                );
            }
        }
        return sent;
    }
}

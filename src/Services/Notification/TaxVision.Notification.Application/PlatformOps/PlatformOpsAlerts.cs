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

    /// <summary>Un problema que sigue igual se recuerda una vez por ventana (un día).</summary>
    public int ThrottleMinutes { get; set; } = 1440;

    /// <summary>Pausa mínima entre dos avisos, aunque aparezcan problemas nuevos.</summary>
    public int MinGapMinutes { get; set; } = 60;
}

public static class PlatformOpsProblems
{
    public const string OutboxStale = "outbox_stale";
    public const string DeadLetters = "dead_letters";
    public const string JobFailing = "job_failing";
}

/// <summary>Un problema de un servicio: solo metadatos.</summary>
public sealed record PlatformOpsIssue(string Service, string Problem, string? Job, int Count, long? AgeSeconds);

/// <summary>
/// El aviso a los operadores con todo lo pendiente. <c>AlertId</c> sale de los problemas y la ventana: si el candado de
/// Redis falla, el registro de envíos igual deduplica por destinatario.
/// </summary>
public sealed record RaisePlatformOpsAlert(
    Guid TenantId,
    Guid AlertId,
    IReadOnlyList<PlatformOpsIssue> Issues,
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
    /// <summary>True si nadie avisó de este servicio y problema dentro de la ventana (y la estrena).</summary>
    Task<bool> TryAcquireAsync(string service, string problem, TimeSpan window, CancellationToken ct);

    Task ReleaseAsync(string service, string problem, CancellationToken ct);
}

public static class PlatformOpsAlertRules
{
    public static IReadOnlyList<PlatformOpsIssue> Evaluate(PlatformStatus status, PlatformOpsAlertOptions options)
    {
        var issues = new List<PlatformOpsIssue>();

        foreach (var service in status.Services)
        {
            if (service.Status is not { } messaging)
                continue;
            if (messaging.Outbox.OldestAgeSeconds is { } age && age >= options.OutboxAgeMinutes * 60L)
                issues.Add(new(service.Service, PlatformOpsProblems.OutboxStale, null, messaging.Outbox.Count, age));
            if (messaging.DeadLetters.Count > 0)
                issues.Add(
                    new(
                        service.Service,
                        PlatformOpsProblems.DeadLetters,
                        null,
                        messaging.DeadLetters.Count,
                        messaging.DeadLetters.OldestAgeSeconds
                    )
                );
        }

        // Una línea por servicio: el job con más fallos seguidos.
        foreach (
            var job in status
                .Jobs.Where(j => j.ConsecutiveFailures >= Math.Max(1, options.JobConsecutiveFailures))
                .GroupBy(j => j.Service, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(j => j.ConsecutiveFailures).First())
        )
            issues.Add(new(job.Service, PlatformOpsProblems.JobFailing, job.Job, job.ConsecutiveFailures, null));

        return issues;
    }

    public static RaisePlatformOpsAlert Digest(
        IReadOnlyList<PlatformOpsIssue> issues,
        PlatformOpsAlertOptions options,
        DateTimeOffset now
    ) =>
        new(
            PlatformTenant.Id,
            AlertId(issues, now, Window(options)),
            issues,
            now.UtcDateTime,
            $"ops-alert-{now.UtcDateTime:yyyyMMddHHmm}"
        );

    public static TimeSpan Window(PlatformOpsAlertOptions options) =>
        TimeSpan.FromMinutes(Math.Max(1, options.ThrottleMinutes));

    private static Guid AlertId(IReadOnlyList<PlatformOpsIssue> issues, DateTimeOffset now, TimeSpan window)
    {
        var problems = string.Join(',', issues.Select(i => $"{i.Service}:{i.Problem}").Order(StringComparer.Ordinal));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"platform-ops|{problems}|{now.UtcTicks / window.Ticks}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}

/// <summary>
/// Una vuelta del monitor: lee el estado del Gateway, aplica los umbrales y manda un solo aviso con todo lo pendiente
/// cuando hay algo nuevo o ya toca recordarlo. Si el envío falla, libera la ventana y la vuelta siguiente lo reintenta.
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
    /// <summary>Candado común: la pausa mínima entre dos avisos, sean del servicio que sean.</summary>
    private static readonly PlatformOpsIssue AnyService = new("all", "alert", null, 0, null);

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var current = await status.ReadAsync(ct);
        if (current is null)
        {
            logger.LogWarning("The Gateway did not return the system status; no ops alerts this round.");
            return 0;
        }

        var settings = options.Value;
        var window = PlatformOpsAlertRules.Window(settings);
        var issues = PlatformOpsAlertRules.Evaluate(current, settings);

        var due = new List<PlatformOpsIssue>();
        foreach (var issue in issues)
            if (await AcquireAsync(issue, window, ct))
                due.Add(issue);
        if (due.Count == 0)
            return 0;

        if (!await AcquireAsync(AnyService, TimeSpan.FromMinutes(Math.Max(1, settings.MinGapMinutes)), ct))
        {
            await ReleaseAsync(due);
            return 0;
        }

        // Lo ya avisado va en el mismo correo y estrena ventana: un recordatorio al día para todo.
        foreach (var issue in issues.Except(due))
        {
            await ReleaseAsync([issue]);
            await AcquireAsync(issue, window, ct);
        }

        try
        {
            await raise(PlatformOpsAlertRules.Digest(issues, settings, clock.GetUtcNow()), ct);
            return 1;
        }
        catch (Exception ex)
        {
            await ReleaseAsync([.. issues, AnyService]);
            if (ex is OperationCanceledException)
                throw;
            logger.LogError(ex, "The ops alert with {Count} problems could not be sent.", issues.Count);
            return 0;
        }
    }

    private Task<bool> AcquireAsync(PlatformOpsIssue issue, TimeSpan window, CancellationToken ct) =>
        throttle.TryAcquireAsync(issue.Service, issue.Problem, window, ct);

    // Sin el token de la vuelta: al apagar el servicio también hay que soltar la ventana.
    private async Task ReleaseAsync(IReadOnlyList<PlatformOpsIssue> issues)
    {
        foreach (var issue in issues)
            await throttle.ReleaseAsync(issue.Service, issue.Problem, CancellationToken.None);
    }
}

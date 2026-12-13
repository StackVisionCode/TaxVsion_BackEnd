using BuildingBlocks.Authorization;
using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Jobs;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure.Persistence;

namespace TaxVision.Signature.Infrastructure.Scheduling;

/// <summary>
/// SP-19 (D-98): los enlaces abiertos que se enviaron sin vencimiento reciben uno a 30 días de la
/// primera pasada. Solo escribe los campos de vencimiento; una unidad por oficina con su aviso en el
/// outbox. Es idempotente: lo que ya vence no vuelve a salir como candidato.
/// </summary>
public sealed class SigningLinkExpirationBackfillJob(
    IServiceProvider serviceProvider,
    ILogger<SigningLinkExpirationBackfillJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas.</summary>
    public const string JobName = "signature-link-expiration-backfill";

    /// <summary>Vida que reciben los enlaces viejos desde la primera pasada.</summary>
    public static readonly TimeSpan GracePeriod = TimeSpan.FromDays(30);

    private const string LockKey = "signature:link-expiration-backfill";
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lifetime = serviceProvider.GetRequiredService<IHostApplicationLifetime>();
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                    JobName,
                    clock ?? TimeProvider.System,
                    RunOnceAsync,
                    stoppingToken
                );
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "SigningLinkExpirationBackfillJob iteration failed.");
            }

            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (TaskCanceledException)
            {
                break;
            }
        }
    }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        await using var handle = await serviceProvider
            .GetRequiredService<IDistributedLock>()
            .AcquireAsync(LockKey, TimeSpan.FromMinutes(30), ct);
        if (!handle.IsAcquired)
            return;

        List<Guid> tenants;
        using (var scope = serviceProvider.CreateScope())
            tenants = await MissingExpiration(scope.ServiceProvider.GetRequiredService<SignatureDbContext>())
                .Select(r => r.TenantId)
                .Distinct()
                .ToListAsync(ct);
        if (tenants.Count == 0)
            return;

        var expiresAtUtc = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime.Add(GracePeriod);
        var summary = await BackfillAsync(tenants, expiresAtUtc, ct);
        logger.LogInformation(
            "SigningLinkExpirationBackfillJob gave an expiration to the links of {Committed} offices ({Conflicts} modified concurrently, {Failed} failed).",
            summary.Committed,
            summary.Conflicts,
            summary.Failed
        );
    }

    // Una unidad por oficina: los vencimientos y el aviso se confirman juntos.
    internal Task<JobBatchSummary> BackfillAsync(
        IReadOnlyList<Guid> tenantIds,
        DateTime expiresAtUtc,
        CancellationToken ct
    ) =>
        TransactionalJobUnit.RunEachAsync<Guid, SignatureDbContext>(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            tenantIds,
            async (tenantId, unit, token) =>
            {
                var requests = await MissingExpiration(unit.DbContext)
                    .Where(r => r.TenantId == tenantId)
                    .ToListAsync(token);
                var assigned = requests.Count(r => r.AssignMissingExpiration(expiresAtUtc));
                if (assigned == 0)
                    return false;

                await unit.PublishAsync(
                    new SignatureLinksExpirationAssignedIntegrationEvent
                    {
                        TenantId = tenantId,
                        CorrelationId = Guid.NewGuid().ToString("N"),
                        RequestCount = assigned,
                        ExpiresAtUtc = expiresAtUtc,
                        AudiencePermission = SignaturePermissions.RequestManage,
                    }
                );
                return true;
            },
            logger,
            ct
        );

    // Enviadas y abiertas, sin reloj (escaneo entre oficinas).
    private static IQueryable<SignatureRequest> MissingExpiration(SignatureDbContext db) =>
        db
            .SignatureRequests.IgnoreQueryFilters()
            .Where(r =>
                r.Status == SignatureRequestStatus.InProgress && (r.ExpiresAtUtc == null || !r.ExpirationEnabled)
            );
}

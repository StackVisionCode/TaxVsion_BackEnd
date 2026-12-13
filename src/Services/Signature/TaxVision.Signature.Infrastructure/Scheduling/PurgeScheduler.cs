using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Jobs;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Limits;
using TaxVision.Signature.Application.Platform;
using TaxVision.Signature.Domain.Platform;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure.Persistence;

namespace TaxVision.Signature.Infrastructure.Scheduling;

/// <summary>Interruptor operativo del job y tamaño del lote. Los años de retención son de cada tenant.</summary>
public sealed class PurgeSchedulerOptions
{
    public const string SectionName = "Signature:Purge";

    public bool Enabled { get; set; } = false;

    public int BatchSize { get; set; } = 100;
}

/// <summary>
/// Job diario que purga, tenant por tenant, las solicitudes en estado terminal más viejas que su retención y
/// sin <c>LegalHold</c>. CP-02: entran todas las oficinas con el plazo de cada una (nunca menos que el mínimo
/// del plan); el interruptor de la oficina y <c>signature.purge_allowed</c> ya no lo deciden. El modo lo pone el
/// dueño en la consola (<see cref="SignaturePurgeMode"/>, simulación por defecto). Borrar la solicitud borra
/// en cascada firmantes, campos y códigos; la auditoría y los consentimientos se conservan como prueba, y el
/// aviso de purga lleva a CloudStorage a borrar los PDF, el acta y las imágenes de firma (CP-16).
/// </summary>
public sealed class PurgeScheduler(
    IServiceProvider serviceProvider,
    IOptions<PurgeSchedulerOptions> options,
    ILogger<PurgeScheduler> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "signature-purge";

    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lifetime = serviceProvider.GetRequiredService<IHostApplicationLifetime>();
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            await RunOnceSafeAsync(stoppingToken);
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

    private async Task RunOnceSafeAsync(CancellationToken ct)
    {
        try
        {
            await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                JobName,
                clock ?? TimeProvider.System,
                RunOnceAsync,
                ct
            );
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "PurgeScheduler iteration failed.");
        }
    }

    private Task RunOnceAsync(CancellationToken ct) => RunAsync(ct);

    // CP-02: entran todas las oficinas con solicitudes terminadas, con su plazo (D-11, Privacidad §12.2). El modo
    // sale de la consola: en simulación solo cuenta por oficina; en real borra.
    internal async Task<SignaturePurgeRun> RunAsync(CancellationToken ct)
    {
        var byTenant = new Dictionary<Guid, int>();
        var opt = options.Value;
        if (!opt.Enabled)
            return new SignaturePurgeRun(SignaturePurgeMode.DryRun, byTenant);

        SignaturePurgeMode mode;
        List<Guid> tenantIds;
        using (var scope = serviceProvider.CreateScope())
        {
            mode = (
                await scope.ServiceProvider.GetRequiredService<ISignaturePlatformSettingsProvider>().GetAsync(ct)
            ).PurgeMode;
            tenantIds = await scope
                .ServiceProvider.GetRequiredService<SignatureDbContext>()
                .SignatureRequests.IgnoreQueryFilters()
                .Where(IsTerminal)
                .Select(r => r.TenantId)
                .Distinct()
                .ToListAsync(ct);
        }

        foreach (var tenantId in tenantIds)
        {
            // Un scope por tenant: un fallo en uno no deja cambios a medias en el siguiente.
            try
            {
                var count = await PurgeTenantAsync(tenantId, mode, opt.BatchSize, ct);
                if (count > 0)
                    byTenant[tenantId] = count;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "PurgeScheduler failed for tenant {TenantId}.", tenantId);
            }
        }

        if (mode == SignaturePurgeMode.DryRun)
            logger.LogInformation(
                "Signature purge dry run: {Requests} requests in {Tenants} offices would be purged.",
                byTenant.Values.Sum(),
                byTenant.Count
            );
        return new SignaturePurgeRun(mode, byTenant);
    }

    // Mismos estados que ListPurgeCandidatesAsync.
    private static readonly System.Linq.Expressions.Expression<Func<SignatureRequest, bool>> IsTerminal = r =>
        r.Status == SignatureRequestStatus.Completed
        || r.Status == SignatureRequestStatus.Rejected
        || r.Status == SignatureRequestStatus.Canceled
        || r.Status == SignatureRequestStatus.Expired;

    private async Task<int> PurgeTenantAsync(
        Guid tenantId,
        SignaturePurgeMode mode,
        int batchSize,
        CancellationToken ct
    )
    {
        DateTime cutoff;
        List<Guid> candidates;
        using (var scope = serviceProvider.CreateScope())
        {
            var policy = await scope
                .ServiceProvider.GetRequiredService<ISignatureLimitsResolver>()
                .ResolveAsync(tenantId, ct);
            cutoff = DateTime.UtcNow.AddYears(-policy.RetentionYears);

            if (mode == SignaturePurgeMode.DryRun)
            {
                var count = await scope
                    .ServiceProvider.GetRequiredService<SignatureDbContext>()
                    .SignatureRequests.IgnoreQueryFilters()
                    .Where(IsTerminal)
                    .CountAsync(r => r.TenantId == tenantId && !r.LegalHold && r.UpdatedAtUtc <= cutoff, ct);
                if (count > 0)
                    logger.LogInformation(
                        "Signature purge dry run: tenant {TenantId} would purge {Count} requests older than {Cutoff}.",
                        tenantId,
                        count,
                        cutoff
                    );
                return count;
            }

            var batch = await scope
                .ServiceProvider.GetRequiredService<ISignatureRequestRepository>()
                .ListPurgeCandidatesAsync(tenantId, cutoff, batchSize, ct);
            candidates = batch.Select(request => request.Id).ToList();
        }

        if (candidates.Count == 0)
            return 0;

        var summary = await PurgeAsync(tenantId, candidates, DateTime.UtcNow, ct);

        logger.LogInformation(
            "PurgeScheduler removed {Count} of {Total} signature requests of tenant {TenantId} older than {Cutoff}.",
            summary.Committed,
            summary.Total,
            tenantId,
            cutoff
        );
        return summary.Committed;
    }

    // SIG-10: una unidad por solicitud; el borrado y su aviso se confirman juntos o no queda ninguno.
    internal Task<JobBatchSummary> PurgeAsync(
        Guid tenantId,
        IReadOnlyList<Guid> requestIds,
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        TransactionalJobUnit.RunEachAsync<Guid, SignatureDbContext>(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            requestIds,
            async (requestId, unit, token) =>
            {
                var repository = unit.Services.GetRequiredService<ISignatureRequestRepository>();
                var request = await repository.GetByIdAsync(tenantId, requestId, token);
                if (request is null || request.LegalHold)
                    return false;

                repository.Remove(request);
                await unit.PublishAsync(
                    new SignatureRequestPurgedIntegrationEvent
                    {
                        TenantId = tenantId,
                        CorrelationId = Guid.NewGuid().ToString("N"),
                        SignatureRequestId = request.Id,
                        PurgedAtUtc = nowUtc,
                        SignatureImageFileIds = request
                            .Signers.Select(signer => signer.SignatureImageFileId)
                            .OfType<Guid>()
                            .Distinct()
                            .ToList(),
                    }
                );
                return true;
            },
            logger,
            ct
        );
}

/// <summary>Resultado de una corrida: modo y solicitudes candidatas (o borradas) por oficina.</summary>
public sealed record SignaturePurgeRun(SignaturePurgeMode Mode, IReadOnlyDictionary<Guid, int> ByTenant);

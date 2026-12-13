using BuildingBlocks.Jobs;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Infrastructure.Persistence;

namespace TaxVision.Subscription.Infrastructure.Scheduling;

/// <summary>
/// CP-03 (D-12): oficinas que cancelaron o no pagan. Avisa a 30, 7 y 1 día del cierre (7 y 1 en la prueba vencida,
/// D-78) y, al vencer la ventana de exportación, pide a Tenant que cierre la oficina (entra en la purga de siempre). Una
/// oficina por transacción con outbox; cada unidad vuelve a leer la suscripción, así que una oficina que pagó a tiempo
/// no se cierra.
/// </summary>
public sealed class OfficeClosureJob(
    IServiceScopeFactory scopeFactory,
    IDistributedLockFactory lockFactory,
    ILogger<OfficeClosureJob> logger
) : PeriodicSubscriptionJob(scopeFactory, lockFactory, logger, TimeSpan.FromHours(6), TimeSpan.FromMinutes(30))
{
    private const int BatchSize = 200;

    private static readonly SubscriptionStatus[] EndingStatuses =
    [
        SubscriptionStatus.PastDue,
        SubscriptionStatus.Suspended,
        SubscriptionStatus.Cancelled,
        SubscriptionStatus.Expired,
    ];

    protected override string JobName => "office-closure";

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var subscriptions = services.GetRequiredService<ISubscriptionRepository>();
        var policy = await PolicyAsync(services.GetRequiredService<IPlatformCommercialSettingsRepository>(), ct);

        var nowUtc = DateTime.UtcNow;
        var afterTenantId = Guid.Empty;
        var steps = 0;
        while (!ct.IsCancellationRequested)
        {
            var batch = await subscriptions.GetByStatusesAsync(EndingStatuses, afterTenantId, BatchSize, ct);
            if (batch.Count == 0)
                break;

            var summary = await AdvanceAsync([.. batch.Select(s => s.TenantId)], policy, nowUtc, ct);
            steps += summary.Committed;

            afterTenantId = batch[^1].TenantId;
            if (batch.Count < BatchSize)
                break;
        }

        if (steps > 0)
            Logger.LogInformation("OfficeClosureJob reviewed the closure of {Count} office(s).", steps);
    }

    internal static async Task<OfficeClosurePolicy> PolicyAsync(
        IPlatformCommercialSettingsRepository settings,
        CancellationToken ct
    )
    {
        var row = await settings.GetAsync(ct);
        return row is null
            ? new OfficeClosurePolicy(
                PlatformCommercialSettings.DefaultUnpaidClosureGraceDays,
                PlatformCommercialSettings.DefaultClosureExportWindowDays
            )
            : new OfficeClosurePolicy(
                row.UnpaidClosureGraceDays,
                row.ClosureExportWindowDays,
                row.TrialExpiredClosureDays
            );
    }

    internal Task<JobBatchSummary> AdvanceAsync(
        IReadOnlyList<Guid> tenantIds,
        OfficeClosurePolicy policy,
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        RunUnitsAsync(tenantIds, (tenantId, unit, token) => AdvanceOneAsync(unit, tenantId, policy, nowUtc, token), ct);

    // La fila y el aviso (o el pedido de cierre) se confirman juntos: el aviso sale una sola vez.
    private static async Task<bool> AdvanceOneAsync(
        JobUnitContext<SubscriptionDbContext> unit,
        Guid tenantId,
        OfficeClosurePolicy policy,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        unit.UseTenant(tenantId);
        var subscription = await unit
            .Services.GetRequiredService<ISubscriptionRepository>()
            .GetByTenantIdAsync(tenantId, ct);
        if (subscription is null)
            return false;

        var step = subscription.AdvanceOfficeClosure(nowUtc, policy);
        // Una traza por oficina y pasada del job.
        var correlationId = Guid.NewGuid().ToString("N");
        switch (step.Kind)
        {
            case OfficeClosureStepKind.Notice:
                await unit.PublishAsync(
                    new OfficeClosureNoticeDueIntegrationEvent
                    {
                        CorrelationId = correlationId,
                        TenantId = tenantId,
                        OfficeTenantId = tenantId,
                        ClosesAtUtc = step.ClosesAtUtc!.Value,
                        DaysBefore = step.DaysBefore!.Value,
                        Cause = step.Cause!,
                    }
                );
                return true;
            case OfficeClosureStepKind.Close:
                await unit.PublishAsync(
                    new OfficeClosureDueIntegrationEvent
                    {
                        CorrelationId = correlationId,
                        TenantId = tenantId,
                        OfficeTenantId = tenantId,
                        Cause = step.Cause!,
                        ClosesAtUtc = step.ClosesAtUtc!.Value,
                    }
                );
                return true;
            default:
                // Puede haber limpiado una fecha vieja (la oficina volvió a pagar): se guarda sin publicar.
                return true;
        }
    }
}

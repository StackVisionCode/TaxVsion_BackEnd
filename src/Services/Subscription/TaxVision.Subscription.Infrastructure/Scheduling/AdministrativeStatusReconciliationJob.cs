using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlements;
using TaxVision.Subscription.Application.Subscriptions.IntegrationEvents;

namespace TaxVision.Subscription.Infrastructure.Scheduling;

/// <summary>
/// Red de seguridad diaria por si se perdió un <c>TenantStatusChanged</c>: recorre el directorio de Tenant y aplica
/// lo mismo que el consumidor (retención o liberación, cobros cortados, cierre). Idempotente por la versión de Tenant:
/// una oficina al día no cambia nada. Una oficina por unidad con outbox: el cambio y lo que se publica van juntos.
/// </summary>
public sealed class AdministrativeStatusReconciliationJob(
    IServiceScopeFactory scopeFactory,
    IDistributedLockFactory lockFactory,
    ILogger<AdministrativeStatusReconciliationJob> logger
) : PeriodicSubscriptionJob(scopeFactory, lockFactory, logger, Interval, TimeSpan.FromMinutes(30))
{
    internal static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private const int PageSize = 200;

    protected override string JobName => "administrative-status-reconciliation";

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var directory = services.GetRequiredService<ITenantStatusDirectory>();
        var nowUtc = DateTime.UtcNow;
        // El job es el origen de la traza: un id por pasada.
        var correlationId = Guid.NewGuid().ToString("N");
        var fixedOffices = 0;
        for (var page = 1; ; page++)
        {
            var offices = await directory.ListPageAsync(page, PageSize, ct);
            if (offices is null)
            {
                Logger.LogWarning(
                    "AdministrativeStatusReconciliationJob stopped at page {Page}: Tenant did not answer.",
                    page
                );
                break;
            }

            var summary = await RunUnitsAsync(
                offices.Where(office => office.TenantId != PlatformTenant.Id),
                (office, unit, token) =>
                {
                    unit.UseTenant(office.TenantId);
                    return ReconcileAsync(
                        unit.Services.GetRequiredService<ISubscriptionRepository>(),
                        superseded => unit.PublishAsync(superseded),
                        recalculate => unit.PublishAsync(recalculate),
                        office,
                        nowUtc,
                        correlationId,
                        token
                    );
                },
                ct
            );
            fixedOffices += summary.Committed;

            if (offices.Count < PageSize)
                break;
        }

        if (fixedOffices > 0)
            Logger.LogInformation(
                "AdministrativeStatusReconciliationJob brought {Count} office(s) in line with the Tenant directory.",
                fixedOffices
            );
    }

    /// <summary>
    /// Aplica el estado del directorio a la suscripción de la oficina y publica por el outbox de la unidad lo mismo
    /// que el consumidor. Devuelve si hubo algo que confirmar.
    /// </summary>
    internal static async Task<bool> ReconcileAsync(
        ISubscriptionRepository subscriptions,
        Func<RenewalChargesSupersededIntegrationEvent, ValueTask> publishSuperseded,
        Func<RecalculateEntitlementsCommand, ValueTask> publishRecalculation,
        TenantDirectoryStatus office,
        DateTime nowUtc,
        string correlationId,
        CancellationToken ct
    )
    {
        var subscription = await subscriptions.GetByTenantIdAsync(office.TenantId, ct);
        if (subscription is null)
            return false;

        var outcome = TenantAdministrativeStatusSync.Apply(
            subscription,
            office.Status,
            office.IsActive,
            office.Version,
            nowUtc
        );
        if (!outcome.Changed)
            return false;

        if (outcome.StoppedChargeKeys.Count > 0)
            await publishSuperseded(
                new RenewalChargesSupersededIntegrationEvent
                {
                    TenantId = office.TenantId,
                    IdempotencyKeys = outcome.StoppedChargeKeys,
                    CorrelationId = correlationId,
                }
            );
        if (outcome.HoldChanged)
            await publishRecalculation(new RecalculateEntitlementsCommand(office.TenantId));
        return true;
    }
}

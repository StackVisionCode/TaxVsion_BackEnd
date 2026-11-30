using BuildingBlocks.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.PriceMigrations;
using TaxVision.Subscription.Domain.Migrations;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Infrastructure.Persistence;

namespace TaxVision.Subscription.Infrastructure.Scheduling;

/// <summary>
/// PRC-01: ejecuta las migraciones de precio, UNA oficina por transacción con outbox: agenda el precio en sus ítems y
/// publica su aviso (<c>SubscriptionPriceChangeScheduledIntegrationEvent</c>) con el mismo commit. Una migración
/// cancelada desagenda lo que todavía no entró. Repetir la pasada no duplica nada: cada oficina se marca al procesarla.
/// </summary>
public sealed class PriceMigrationJob(
    IServiceScopeFactory scopeFactory,
    IDistributedLockFactory lockFactory,
    ILogger<PriceMigrationJob> logger
) : PeriodicSubscriptionJob(scopeFactory, lockFactory, logger, Interval, TimeSpan.FromMinutes(10))
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    protected override string JobName => "price-migration";

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var migrations = await services.GetRequiredService<IPriceMigrationRepository>().ListWithWorkAsync(ct);
        foreach (var migration in migrations)
        {
            // El job es el origen de la traza: un id por migración y pasada.
            var correlationId = Guid.NewGuid().ToString("N");
            foreach (var tenantId in migration.PendingTenantIds())
                await ProcessOfficeAsync(migration.Id, tenantId, cancel: false, correlationId, ct);
            foreach (var tenantId in migration.ScheduledTenantIds())
                await ProcessOfficeAsync(migration.Id, tenantId, cancel: true, correlationId, ct);
        }
    }

    internal Task ProcessOfficeAsync(
        Guid migrationId,
        Guid tenantId,
        bool cancel,
        string correlationId,
        CancellationToken ct
    ) =>
        RunUnitAsync(
            async (unit, token) =>
            {
                unit.UseTenant(tenantId);
                var migration = await unit
                    .Services.GetRequiredService<IPriceMigrationRepository>()
                    .GetForUpdateAsync(migrationId, token);
                if (migration is null)
                    return false;

                var holdings = await HoldingsAsync(unit, migration, tenantId, token);
                var nowUtc = DateTime.UtcNow;
                if (cancel)
                {
                    PriceMigrationSteps.UnscheduleOffice(migration, tenantId, holdings, nowUtc);
                    return true;
                }

                var target = await TargetAsync(unit, migration, token);
                if (target is null)
                {
                    migration.MarkBlocked(tenantId, "PriceMigration.EditionNotFound", nowUtc);
                    return true;
                }

                var notice = PriceMigrationSteps.ApplyToOffice(
                    migration,
                    tenantId,
                    holdings,
                    target,
                    correlationId,
                    nowUtc
                );
                if (notice is not null)
                    await unit.PublishAsync(notice);
                return true;
            },
            ct
        );

    private static async Task<IReadOnlyList<IPricedHolding>> HoldingsAsync(
        JobUnitContext<SubscriptionDbContext> unit,
        PriceMigration migration,
        Guid tenantId,
        CancellationToken ct
    )
    {
        if (migration.ConceptKind == PriceConceptKind.AddOn)
        {
            var addOns = await unit
                .Services.GetRequiredService<ITenantAddOnRepository>()
                .GetByTenantIdForUpdateAsync(tenantId, ct);
            return [.. addOns.Where(addOn => addOn.AddOnDefinitionId == migration.ConceptId)];
        }

        var seatType = Enum.Parse<SeatType>(migration.ConceptCode);
        var seats = await unit
            .Services.GetRequiredService<ISubscriptionSeatRepository>()
            .GetByTenantIdForUpdateAsync(tenantId, ct);
        return [.. seats.Where(seat => seat.Type == seatType)];
    }

    private static async Task<IPriceEdition?> TargetAsync(
        JobUnitContext<SubscriptionDbContext> unit,
        PriceMigration migration,
        CancellationToken ct
    )
    {
        var editions = unit.Services.GetRequiredService<IPriceEditionReads>();
        return migration.ConceptKind == PriceConceptKind.AddOn
            ? await editions.GetAddOnEditionAsync(migration.ToEditionId, ct)
            : await editions.GetSeatEditionAsync(migration.ToEditionId, ct);
    }
}

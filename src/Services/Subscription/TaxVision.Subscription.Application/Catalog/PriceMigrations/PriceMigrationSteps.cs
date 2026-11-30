using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Domain.Migrations;
using TaxVision.Subscription.Domain.Pricing;

namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

/// <summary>
/// Lo que el job hace con UNA oficina, sin E/S: agenda el precio de la edición destino en cada ítem para su primera
/// renovación tras el aviso (lo pagado no cambia), lo anota y devuelve el aviso para la oficina, que el job publica en
/// la misma transacción (outbox). Si la oficina ya estaba procesada no devuelve nada: no se avisa dos veces.
/// </summary>
public static class PriceMigrationSteps
{
    public static SubscriptionPriceChangeScheduledIntegrationEvent? ApplyToOffice(
        PriceMigration migration,
        Guid tenantId,
        IReadOnlyList<IPricedHolding> holdings,
        IPriceEdition target,
        string correlationId,
        DateTime nowUtc
    )
    {
        if (!migration.IsPending(tenantId))
            return null;

        var items = PriceMigrationOffices.ToMove(holdings, target);
        if (items.Count == 0)
        {
            migration.MarkSkipped(tenantId, "PriceChange.NothingToMove", nowUtc);
            return null;
        }

        var notBeforeUtc = nowUtc.AddDays(migration.NoticeDays);
        var quote = PriceMigrationOffices.Quote(tenantId, items, target, notBeforeUtc, migration.Id);
        if (quote.BlockedReason is { } blocked || quote.EffectiveAtUtc is not { } effectiveAtUtc)
        {
            migration.MarkBlocked(tenantId, quote.BlockedReason ?? "PriceChange.NoRenewal", nowUtc);
            return null;
        }

        var scheduled = Schedule(migration, items, target, notBeforeUtc, nowUtc);
        if (scheduled is not null)
        {
            migration.MarkBlocked(tenantId, scheduled, nowUtc);
            return null;
        }

        migration.MarkScheduled(tenantId, effectiveAtUtc, nowUtc);
        return Notice(migration, tenantId, quote, items[0].UnitPrice.Currency, effectiveAtUtc, correlationId);
    }

    /// <summary>Migración cancelada: deshace el precio agendado de la oficina si todavía no entró.</summary>
    public static void UnscheduleOffice(
        PriceMigration migration,
        Guid tenantId,
        IReadOnlyList<IPricedHolding> holdings,
        DateTime nowUtc
    )
    {
        if (!migration.IsScheduled(tenantId))
            return;

        foreach (var holding in holdings)
            holding.CancelScheduledPriceChange(migration.Id, migration.RequestedBy, nowUtc);
        migration.MarkUnscheduled(tenantId, nowUtc);
    }

    // Todo o nada: si un ítem no se puede agendar, se deshace lo agendado en esta pasada y se devuelve el motivo.
    private static string? Schedule(
        PriceMigration migration,
        IReadOnlyList<IPricedHolding> items,
        IPriceEdition target,
        DateTime notBeforeUtc,
        DateTime nowUtc
    )
    {
        foreach (var item in items)
        {
            var effective = PriceChangeSchedule.FirstRenewalOnOrAfter(item, notBeforeUtc)!.Value;
            var result = item.SchedulePriceChange(
                target.ContractedPriceFor(item.Units),
                effective,
                migration.Id,
                migration.RequestedBy,
                nowUtc
            );
            if (result.IsFailure)
            {
                foreach (var done in items)
                    done.CancelScheduledPriceChange(migration.Id, migration.RequestedBy, nowUtc);
                return result.Error.Code;
            }
        }

        return null;
    }

    private static SubscriptionPriceChangeScheduledIntegrationEvent Notice(
        PriceMigration migration,
        Guid tenantId,
        PriceMigrationOfficePreview quote,
        string currency,
        DateTime effectiveAtUtc,
        string correlationId
    ) =>
        new()
        {
            TenantId = tenantId,
            CorrelationId = correlationId,
            ConceptKind = migration.ConceptKind.ToString(),
            ConceptCode = migration.ConceptCode,
            ConceptName = migration.ConceptName,
            BillingCycle = quote.Cycle,
            CurrentAmountCents = quote.CurrentAmountCents,
            NewAmountCents = quote.NewAmountCents,
            Currency = currency,
            Quantity = quote.Units,
            EffectiveAtUtc = effectiveAtUtc,
            MigrationId = migration.Id,
        };
}

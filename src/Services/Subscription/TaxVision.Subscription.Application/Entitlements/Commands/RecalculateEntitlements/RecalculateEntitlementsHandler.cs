using BuildingBlocks.Caching;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Subscriptions;
using Wolverine;

namespace TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlements;

public static class RecalculateEntitlementsHandler
{
    public static async Task<Result> Handle(
        RecalculateEntitlementsCommand command,
        ISubscriptionRepository subscriptions,
        IPlanRepository plans,
        IModuleRepository modules,
        ISubscriptionSeatRepository seats,
        ITenantAddOnRepository tenantAddOns,
        IAddOnDefinitionRepository addOnDefinitions,
        ITenantEntitlementOverrideRepository overrides,
        ITenantEntitlementSnapshotRepository snapshots,
        ICapabilityAvailabilityRepository capabilities,
        ICacheService cache,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ILogger<TenantEntitlementSnapshot> logger,
        CancellationToken ct
    )
    {
        var previous = await snapshots.GetByTenantIdAsync(command.TenantId, ct);

        var rebuilt = await EntitlementSnapshotBuilder.BuildAsync(
            command.TenantId,
            subscriptions,
            plans,
            modules,
            seats,
            tenantAddOns,
            addOnDefinitions,
            overrides,
            snapshots,
            ct,
            logger,
            capabilities
        );
        if (rebuilt.IsFailure)
            return Result.Failure(rebuilt.Error);

        var snapshot = rebuilt.Value;
        if (command.OnlyIfChanged && previous is not null && HasSameContent(previous, snapshot))
        {
            logger.LogDebug(
                "Entitlement snapshot of tenant {TenantId} is up to date at revision {Revision}.",
                command.TenantId,
                previous.RevisionNumber
            );
            return Result.Success();
        }

        var changedKeys = ComputeChangedKeys(previous, snapshot);
        var maxStaffUsers = await ComputeMaxStaffUsersAsync(command.TenantId, snapshot, seats, ct);
        var subscription = await subscriptions.GetByTenantIdAsync(command.TenantId, ct);

        var operatorAudit = SubscriptionOperatorAudit.Build(
            command.Operator,
            SubscriptionOperatorAudit.EntitlementsRecalculated,
            nameof(TenantEntitlementSnapshot),
            command.TenantId.ToString(),
            targetTenantId: command.TenantId,
            after: new { revision = snapshot.RevisionNumber, changedKeys = changedKeys.Length }
        );
        if (operatorAudit.IsFailure)
            return operatorAudit;

        await snapshots.UpsertAsync(snapshot, snapshot.RevisionNumber - 1, ct);

        // Guardar antes de publicar: el perdedor de una carrera reintenta sin anunciar su revisión.
        await unitOfWork.SaveChangesAsync(ct);
        await cache.RemoveAsync(EntitlementCacheKeys.Summary(command.TenantId), ct);

        await bus.PublishAsync(
            new TenantEntitlementsChangedIntegrationEvent
            {
                TenantId = command.TenantId,
                RevisionNumber = snapshot.RevisionNumber,
                ChangedKeys = changedKeys,
                PlanCode = snapshot.PlanCode,
                SubscriptionStatus = snapshot.SubscriptionStatus,
                SeatCount = snapshot.SeatCount,
                AvailableSeatCount = snapshot.AvailableSeatCount,
                MaxStaffUsers = maxStaffUsers,
                CurrentPeriodStartUtc = subscription?.CurrentPeriodStartUtc,
                EntitlementValues = BuildEntitlementValues(snapshot),
                OverriddenKeys = snapshot
                    .Entries.Where(entry => entry.Source == EntitlementSource.Override)
                    .Select(entry => entry.Key.Value)
                    .ToArray(),
                PausedKeys = snapshot
                    .Entries.Where(entry => entry.Status == EntitlementStatus.Suspended)
                    .Select(entry => entry.Key.Value)
                    .ToArray(),
                GrantsAccess = GrantsAccess(subscription),
                // V2-F5-L03: el directorio de oficinas de Tenant muestra la retención del cobro.
                IsBillingHeld = subscription?.IsBillingHeld,
                BillingHeldAtUtc = subscription?.BillingHeldAtUtc,
                CorrelationId = correlation.CorrelationId,
            }
        );
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);

        logger.LogInformation(
            "Entitlement snapshot recalculated for tenant {TenantId}: revision {Revision}, {ChangedCount} key(s) changed.",
            command.TenantId,
            snapshot.RevisionNumber,
            changedKeys.Length
        );
        return Result.Success();
    }

    private const string SeatsMaxKey = "seats.max";

    /// <summary>Misma regla que la foto (EntitlementSnapshotBuilder): estado que da acceso y sin cobro retenido.</summary>
    private static bool GrantsAccess(TenantSubscription? subscription) =>
        subscription is not null && SubscriptionAccess.GrantsAccess(subscription.Status) && !subscription.IsBillingHeld;

    /// <summary>Cupo efectivo de usuarios STAFF = `seats.max` incluido en el plan + asientos STAFF
    /// (<see cref="SeatType.Standard"/>) no terminales comprados. Es lo que Auth hace cumplir; los tipos
    /// de asiento no-staff (Portal/Signature/ReadOnly/ServiceAccount) son pools aparte y no cuentan.</summary>
    private static async Task<int> ComputeMaxStaffUsersAsync(
        Guid tenantId,
        TenantEntitlementSnapshot snapshot,
        ISubscriptionSeatRepository seats,
        CancellationToken ct
    )
    {
        var tenantSeats = await seats.GetByTenantIdAsync(tenantId, ct);
        return ParseIncludedSeats(snapshot) + CountActiveStaffSeats(tenantSeats);
    }

    /// <summary>Asientos STAFF (<see cref="SeatType.Standard"/>) que suman al cupo de usuarios del tenant,
    /// por encima del <c>seats.max</c> incluido en el plan. Mismo criterio que
    /// <c>EntitlementSnapshotBuilder.CountSeatsAsync</c>: Cancelled/Expired son terminales y nunca cuentan;
    /// Suspended tampoco (agotamos reintentos de cobro — hasta ReactivateAfterAdminReview deja de ser cupo
    /// vendido, si no, el tenant seguiría invitando empleados a asientos que nadie paga). PastDue sí cuenta:
    /// es la ventana de reintentos (grace natural). Los otros tipos (Portal/Signature/ReadOnly/ServiceAccount)
    /// son pools aparte y nunca entran al cupo staff.</summary>
    public static int CountActiveStaffSeats(IReadOnlyList<SubscriptionSeat> seats) =>
        seats.Count(seat =>
            seat.Type == SeatType.Standard
            && seat.Status is not (SeatStatus.Cancelled or SeatStatus.Expired or SeatStatus.Suspended)
        );

    private static int ParseIncludedSeats(TenantEntitlementSnapshot snapshot)
    {
        foreach (var entry in snapshot.Entries)
        {
            if (entry.Key.Value == SeatsMaxKey && int.TryParse(entry.Value, out var max))
                return max;
        }

        return 0;
    }

    private static IReadOnlyDictionary<string, string> BuildEntitlementValues(TenantEntitlementSnapshot snapshot)
    {
        var values = new Dictionary<string, string>();
        foreach (var entry in snapshot.Entries)
            values[entry.Key.Value] = entry.Value;

        return values;
    }

    /// <summary>Mismo contenido salvo revisión y fecha de cálculo. El cupo de staff (MaxStaffUsers) no se guarda en el
    /// snapshot; lo cubren SeatCount y los asientos que ya publicó el cambio que los movió.</summary>
    private static bool HasSameContent(TenantEntitlementSnapshot previous, TenantEntitlementSnapshot current)
    {
        if (
            previous.PlanCode != current.PlanCode
            || previous.PlanVersionId != current.PlanVersionId
            || previous.SubscriptionStatus != current.SubscriptionStatus
            || previous.SeatCount != current.SeatCount
            || previous.AvailableSeatCount != current.AvailableSeatCount
            || previous.Entries.Count != current.Entries.Count
        )
            return false;

        var previousEntries = new Dictionary<string, EntitlementEntry>();
        foreach (var entry in previous.Entries)
            previousEntries[entry.Key.Value] = entry;

        foreach (var entry in current.Entries)
        {
            if (!previousEntries.TryGetValue(entry.Key.Value, out var before) || before != entry)
                return false;
        }

        return true;
    }

    private static string[] ComputeChangedKeys(TenantEntitlementSnapshot? previous, TenantEntitlementSnapshot current)
    {
        var previousValues = new Dictionary<string, string>();
        if (previous is not null)
        {
            foreach (var entry in previous.Entries)
                previousValues[entry.Key.Value] = entry.Value;
        }

        var changed = new List<string>();
        foreach (var entry in current.Entries)
        {
            if (!previousValues.TryGetValue(entry.Key.Value, out var previousValue) || previousValue != entry.Value)
                changed.Add(entry.Key.Value);
        }

        return changed.ToArray();
    }
}

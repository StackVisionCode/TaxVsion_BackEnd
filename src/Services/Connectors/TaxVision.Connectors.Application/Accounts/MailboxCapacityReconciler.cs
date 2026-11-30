using BuildingBlocks.Quotas;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Connectors.Application.Abstractions;
using TaxVision.Connectors.Domain.Accounts;
using Wolverine;

namespace TaxVision.Connectors.Application.Accounts;

/// <summary>
/// Conciliación diaria del tope de buzones (COM-011): compara los buzones vivos de cada oficina con lo usado en el
/// libro y corrige la diferencia con operaciones del libro (quedan en su traza), una oficina por transacción con
/// outbox. Deja un log estructurado con la oficina, lo usado antes y después. Nunca desconecta un buzón.
/// </summary>
public sealed class MailboxCapacityReconciler(
    IMailboxCapacityTallies tallies,
    IQuotaLedger ledger,
    MailboxCapacity capacity,
    IOutboxUnit unit,
    IMailboxQuotaModeReader modes,
    ILogger<MailboxCapacityReconciler> logger
)
{
    /// <summary>Devuelve cuántas oficinas se corrigieron.</summary>
    public async Task<int> ReconcileAsync(CancellationToken ct)
    {
        if (await modes.GetAsync(ct) == MailboxCapacityMode.Off)
            return 0;

        var corrected = 0;
        foreach (var tally in await tallies.ListAsync(ct))
            if (await ReconcileTenantAsync(tally, ct))
                corrected++;
        return corrected;
    }

    private async Task<bool> ReconcileTenantAsync(MailboxCapacityTally tally, CancellationToken ct)
    {
        var before = await UsageAsync(tally.TenantId, ct);
        var drift = MailboxCapacityDrift.Of(tally);
        if (drift.IsEmpty)
        {
            WarnIfCounterDrifts(tally, before);
            return false;
        }

        await unit.RunAsync((outbox, token) => CorrectAsync(tally.TenantId, drift, outbox, token), ct);
        var after = await UsageAsync(tally.TenantId, ct);
        logger.LogInformation(
            "Mailbox capacity reconciled for tenant {TenantId}: {LiveMailboxes} live mailbox(es), used {UsedBefore} -> {UsedAfter} (counted {Counted}, released {Released}).",
            tally.TenantId,
            tally.LiveAccountIds.Count,
            before.Used,
            after.Used,
            drift.Uncounted.Count,
            drift.Orphaned.Count
        );
        return true;
    }

    private async Task<bool> CorrectAsync(
        Guid tenantId,
        MailboxCapacityDrift drift,
        IMessageBus outbox,
        CancellationToken ct
    )
    {
        Result<QuotaUsage>? last = null;
        foreach (var accountId in drift.Uncounted)
            last = await capacity.RestoreUnitAsync(tenantId, accountId, ct);
        foreach (var operationId in drift.Orphaned)
            last = await capacity.ReleaseOrphanUnitAsync(tenantId, operationId, ct);
        if (last is { } usage)
            await capacity.PublishUsageAsync(tenantId, usage, outbox);
        return true;
    }

    // Unidades en orden pero contador distinto: no se corrige solo (solo el libro escribe el contador).
    private void WarnIfCounterDrifts(MailboxCapacityTally tally, QuotaUsage usage)
    {
        var committed = tally.LiveUnits.Count(u => u.Status == QuotaReservationStatus.Committed);
        if (usage.Used != committed)
            logger.LogWarning(
                "Mailbox counter of tenant {TenantId} says {Used} used but {Committed} unit(s) are confirmed; left for review.",
                tally.TenantId,
                usage.Used,
                committed
            );
    }

    private Task<QuotaUsage> UsageAsync(Guid tenantId, CancellationToken ct) =>
        ledger.GetUsageAsync(tenantId, MailboxCapacity.Key, UsagePeriod.OngoingKey, ct);
}

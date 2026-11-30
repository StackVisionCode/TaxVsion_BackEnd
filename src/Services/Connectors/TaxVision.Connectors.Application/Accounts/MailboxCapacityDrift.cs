using BuildingBlocks.Quotas;

namespace TaxVision.Connectors.Application.Accounts;

/// <summary>
/// Diferencia entre los buzones vivos de una oficina y el libro: buzones vivos sin unidad y unidades usadas de buzones
/// que ya no están vivos. Una reserva sin confirmar no se toca: es un alta en curso y la vence el barrido.
/// </summary>
public sealed record MailboxCapacityDrift(IReadOnlyList<Guid> Uncounted, IReadOnlyList<string> Orphaned)
{
    public bool IsEmpty => Uncounted.Count == 0 && Orphaned.Count == 0;

    public static MailboxCapacityDrift Of(MailboxCapacityTally tally)
    {
        var live = tally.LiveAccountIds.ToHashSet();
        var counted = tally.LiveUnits.Select(unit => unit.AccountId).ToHashSet();
        var uncounted = tally.LiveAccountIds.Where(id => !counted.Contains(id)).Distinct().ToArray();
        var orphaned = tally
            .LiveUnits.Where(unit => unit.Status == QuotaReservationStatus.Committed && !live.Contains(unit.AccountId))
            .Select(unit => unit.OperationId)
            .ToArray();
        return new MailboxCapacityDrift(uncounted, orphaned);
    }
}

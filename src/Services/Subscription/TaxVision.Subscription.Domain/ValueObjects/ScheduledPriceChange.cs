namespace TaxVision.Subscription.Domain.ValueObjects;

/// <summary>El precio de un ciclo antes y después de un cambio agendado, en centavos.</summary>
public sealed record ScheduledPriceChange(BillingCycle Cycle, long CurrentCents, long NewCents, string Currency)
{
    public bool Changes => CurrentCents != NewCents;
}

namespace TaxVision.Subscription.Domain.ValueObjects;

/// <summary>
/// Los dos precios (mensual y anual) de la edición que compró la oficina. Quedan fijos: al cambiar de ciclo se usa el
/// otro precio guardado (PRC-02) y solo una migración de precio los cambia (PRC-01).
/// </summary>
public sealed record ContractedPrice(Guid? EditionId, Money? Monthly, Money? Yearly)
{
    public static readonly ContractedPrice None = new(null, null, null);

    public bool IsRecorded => EditionId is not null || Monthly is not null || Yearly is not null;

    public Money? For(BillingCycle cycle) =>
        cycle switch
        {
            BillingCycle.Monthly => Monthly,
            BillingCycle.Yearly => Yearly,
            _ => null,
        };

    /// <summary>Lo que de verdad pagó en el ciclo de la compra manda sobre el precio del catálogo.</summary>
    public ContractedPrice WithPaid(BillingCycle cycle, Money paid) =>
        cycle switch
        {
            BillingCycle.Monthly => this with { Monthly = paid },
            BillingCycle.Yearly => this with { Yearly = paid },
            _ => this,
        };
}

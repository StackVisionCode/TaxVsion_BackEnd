using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.Metrics;

/// <summary>Un add-on vigente de la oficina: precio por unidad del ciclo y unidades compradas.</summary>
public sealed record MrrAddOnLine(long UnitCents, int Quantity, BillingCycle Cycle, string Currency);

/// <summary>Descuento recurrente vigente: porcentaje (puntos básicos) o monto fijo por cobro.</summary>
public sealed record MrrDiscountTerms(int? PercentBasisPoints, long? AmountCents, string? Currency, bool CoversAddOns);

/// <summary>Lo que la fórmula necesita de una oficina; sin datos de sus clientes.</summary>
public sealed record MrrOffice(
    Guid TenantId,
    string PlanCode,
    SubscriptionStatus Status,
    bool BillingHeld,
    bool Closed,
    BillingCycle Cycle,
    long BaseCents,
    string Currency,
    IReadOnlyList<MrrAddOnLine> AddOns,
    MrrDiscountTerms? Discount
);

/// <summary>Arma la entrada de la fórmula desde el agregado, sus add-ons vigentes y el precio base de su edición.</summary>
public static class MrrOfficeFactory
{
    public static MrrOffice From(
        TenantSubscription subscription,
        (long AmountCents, string Currency)? basePrice,
        IEnumerable<AddOns.TenantAddOn> addOns,
        DateTime nowUtc
    )
    {
        var currency = basePrice?.Currency ?? "USD";
        // Solo el descuento recurrente que ya empezó y cubre el plan de la oficina.
        var discount =
            subscription.ActiveDiscount(nowUtc) is { Duration: not DiscountDuration.Once } active
            && active.StartsAtUtc <= nowUtc
            && (
                active.PlanCode is null
                || string.Equals(active.PlanCode, subscription.PlanCode, StringComparison.OrdinalIgnoreCase)
            )
                ? new MrrDiscountTerms(
                    active.PercentBasisPoints,
                    active.AmountCents,
                    active.Currency,
                    active.AppliesTo == DiscountAppliesTo.BaseSeatsAddOns
                )
                : null;

        return new MrrOffice(
            subscription.TenantId,
            subscription.PlanCode,
            subscription.Status,
            subscription.BillingHeldAtUtc is not null,
            subscription.CancelAtPeriodEnd && subscription.CancellationReason == TenantSubscription.TenantClosedReason,
            subscription.BillingCycle,
            basePrice?.AmountCents ?? 0,
            currency,
            addOns
                .Where(a => a.Status is AddOns.AddOnStatus.Active or AddOns.AddOnStatus.PastDue)
                .Select(a => new MrrAddOnLine(
                    (long)Math.Round(a.UnitPrice.Amount * 100m, MidpointRounding.AwayFromZero),
                    a.Quantity,
                    a.BillingCycle,
                    a.UnitPrice.Currency
                ))
                .ToList(),
            discount
        );
    }
}

/// <summary>MRR y ARR contratados de una moneda.</summary>
public sealed record ContractedMrr(string Currency, long MrrCents, int PayingOffices)
{
    public long ArrCents => MrrCents * 12;
}

/// <summary>
/// V2-F6-L08 — la única fórmula del MRR contratado (decisión del dueño):
/// <list type="number">
/// <item>Cuentan solo las oficinas <c>Active</c> o <c>PastDue</c>; fuera las de prueba, con retención de cobro,
/// cerradas (la plataforma las cerró o la suscripción terminó) y suspendidas.</item>
/// <item>Cada cobro recurrente: el plan (precio base del ciclo) y cada add-on vigente por su cantidad
/// (precio por unidad × unidades).</item>
/// <item>A cada cobro se le resta el descuento vigente que lo cubre, igual que al cobrar: porcentaje redondeado o
/// monto fijo hasta el valor del cobro, en su moneda. Un descuento de un solo cobro no es recurrente y no cuenta.</item>
/// <item>Cada cobro neto se lleva a un mes: anual ÷ 12, trimestral ÷ 3.</item>
/// <item>Se redondea al centavo por oficina y se suma por moneda; ARR = MRR × 12.</item>
/// </list>
/// Los asientos extra no entran: la decisión es plan + add-ons.
/// </summary>
public static class ContractedMrrCalculator
{
    public static bool Counts(MrrOffice office) =>
        office.Status is SubscriptionStatus.Active or SubscriptionStatus.PastDue
        && !office.BillingHeld
        && !office.Closed;

    /// <summary>MRR neto de una oficina en centavos (sin redondear); 0 si no cuenta.</summary>
    public static decimal MonthlyCents(MrrOffice office)
    {
        if (!Counts(office))
            return 0m;

        var total = Monthly(Net(office.BaseCents, office.Currency, office.Discount), office.Cycle);
        foreach (var addOn in office.AddOns.Where(a => a.Quantity > 0 && Same(a.Currency, office.Currency)))
        {
            var gross = addOn.UnitCents * addOn.Quantity;
            var discount = office.Discount is { CoversAddOns: true } ? office.Discount : null;
            total += Monthly(Net(gross, addOn.Currency, discount), addOn.Cycle);
        }

        return total;
    }

    /// <summary>MRR de una oficina redondeado al centavo; es lo que guarda la foto mensual.</summary>
    public static long OfficeMrrCents(MrrOffice office) =>
        (long)Math.Round(MonthlyCents(office), MidpointRounding.AwayFromZero);

    public static IReadOnlyList<ContractedMrr> Calculate(IEnumerable<MrrOffice> offices) =>
        offices
            .Where(Counts)
            .GroupBy(office => office.Currency.ToUpperInvariant())
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new ContractedMrr(group.Key, group.Sum(OfficeMrrCents), group.Count()))
            .ToList();

    private static decimal Net(long grossCents, string currency, MrrDiscountTerms? discount)
    {
        if (grossCents <= 0)
            return 0m;
        if (discount?.PercentBasisPoints is { } basisPoints)
            return grossCents
                - Math.Min(grossCents, Math.Round(grossCents * basisPoints / 10_000m, MidpointRounding.AwayFromZero));
        if (discount?.AmountCents is { } amount && Same(discount.Currency, currency))
            return grossCents - Math.Min(grossCents, amount);
        return grossCents;
    }

    private static decimal Monthly(decimal cents, BillingCycle cycle) =>
        cycle switch
        {
            BillingCycle.Quarterly => cents / 3m,
            BillingCycle.Yearly => cents / 12m,
            _ => cents,
        };

    private static bool Same(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}

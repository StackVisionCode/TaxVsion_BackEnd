using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.Subscriptions;

/// <summary>
/// Lo que cobra un cambio que se paga ya. Si además cambia el ciclo (decisión C2), entran los add-ons y asientos
/// activos al precio vigente del ciclo nuevo, completos y en el mismo pago. Lo comparten la vista previa y el
/// pedido, para que la pantalla no prometa un monto distinto del que se cobra.
/// </summary>
/// <remarks>Las líneas van a precio bruto; <c>TotalCents</c> es lo que se cobra, ya con el descuento.</remarks>
public sealed record PlanChangeQuote(
    IReadOnlyList<PlanChangeLine> Lines,
    long TotalCents,
    long SavingsCents,
    Error? Blocked,
    PlanChangeDiscount? Discount = null
)
{
    public const string AddOnUnavailableCode = "Subscription.CycleSwitch.AddOnUnavailable";

    private static readonly PlanChangeQuote Nothing = new([], 0, 0, null);

    /// <summary>Cambia el ciclo y se cobra ya: los extras van en el mismo pago.</summary>
    public static bool IsCycleSwitch(TenantSubscription subscription, PlanChangeResolution change) =>
        change.Direction == PlanChangeDirection.Upgrade
        && change.RequestedCycle is { } cycle
        && cycle != subscription.BillingCycle;

    public static async Task<PlanChangeQuote> BuildAsync(
        TenantSubscription subscription,
        PlanChangeResolution change,
        ITenantAddOnRepository addOns,
        IAddOnDefinitionRepository definitions,
        ISubscriptionSeatRepository seats,
        ISeatPricingRepository seatPricing,
        CancellationToken ct
    )
    {
        if (change.Direction != PlanChangeDirection.Upgrade)
            return Nothing;

        var cycle = change.EffectiveCycle;
        var planLine = PlanChangeLine.ForPlan(
            change.Plan.Code.Value,
            $"{change.Plan.Name} — {CycleLabel(cycle)}",
            change.TargetAmountCents
        );
        if (!IsCycleSwitch(subscription, change))
            return Discounted(subscription, change, [planLine], 0);

        var tenantAddOns = await addOns.GetByTenantIdForUpdateAsync(subscription.TenantId, ct);
        var tenantSeats = await seats.GetByTenantIdAsync(subscription.TenantId, ct);

        var allowed = BillingCycleSwitch.EnsureCanSwitch(tenantAddOns, tenantSeats);
        if (allowed.IsFailure)
            return new PlanChangeQuote([], 0, 0, allowed.Error);

        var (includedAddOns, includedSeats) = BillingCycleSwitch.IncludedExtras(tenantAddOns, tenantSeats);
        var lines = new List<PlanChangeLine> { planLine };

        foreach (var addOn in includedAddOns)
        {
            var definition = await definitions.GetByIdAsync(addOn.AddOnDefinitionId, ct);
            // PRC-02: el otro precio que la oficina ya tiene guardado, no el del catálogo de hoy.
            var price =
                definition is { Status: AddOnDefinitionStatus.Published }
                && definition.SupportedBillingCycles.Contains(cycle)
                    ? ExtraCycleRepricing.AddOnPrice(addOn, cycle, definition)
                    : null;
            if (definition is null || price is null)
                return BlockedBy(
                    new Error(
                        AddOnUnavailableCode,
                        $"{definition?.Name ?? addOn.AddOnCode} has no {CycleLabel(cycle)} price. Remove it or keep the current billing cycle."
                    )
                );

            lines.Add(
                PlanChangeLine.ForAddOn(
                    addOn.Id,
                    addOn.AddOnCode,
                    $"{definition.Name} — {CycleLabel(cycle)}",
                    addOn.Quantity,
                    Cents(price)
                )
            );
        }

        if (includedSeats.Count > 0)
        {
            var pricing = await seatPricing.GetAsync(ct);
            var priced = includedSeats
                .Select(seat => (seat.Type, Price: ExtraCycleRepricing.SeatPrice(seat, cycle, pricing)))
                .ToList();
            if (priced.Any(seat => seat.Price is null))
                return BlockedBy(BillingCycleSwitch.PriceMissing);

            // PRC-02: cada asiento a su precio guardado; los del mismo tipo y precio van en una línea.
            foreach (
                var group in priced
                    .GroupBy(seat => (seat.Type, Cents: Cents(seat.Price!)))
                    .OrderBy(group => group.Key.Type)
                    .ThenBy(group => group.Key.Cents)
            )
            {
                // Un tipo de asiento sin costo cambia de ciclo igual, pero no ensucia el recibo con $0.
                if (group.Key.Cents > 0)
                    lines.Add(
                        PlanChangeLine.ForSeats(
                            group.Key.Type.ToString(),
                            $"Extra seats ({group.Key.Type}) — {CycleLabel(cycle)}",
                            group.Count(),
                            group.Key.Cents
                        )
                    );
            }
        }

        var total = lines.Sum(line => line.AmountCents);
        return Discounted(
            subscription,
            change,
            lines,
            Savings(subscription, change, includedAddOns, includedSeats, total)
        );
    }

    // El descuento vigente, con las reglas de la renovación: el plan con el de la base (medido contra el plan
    // destino), los extras solo si los cubre. El cobro es el próximo: usa el código de un solo cobro pendiente.
    private static PlanChangeQuote Discounted(
        TenantSubscription subscription,
        PlanChangeResolution change,
        List<PlanChangeLine> lines,
        long savingsCents
    )
    {
        var nowUtc = DateTime.UtcNow;
        var charges = lines
            .Select(line =>
                Common.DiscountedCharge.For(
                    subscription,
                    line.Kind switch
                    {
                        PlanChangeLineKind.Plan => DiscountChargeKind.Base,
                        PlanChangeLineKind.AddOn => DiscountChargeKind.AddOns,
                        _ => DiscountChargeKind.Seats,
                    },
                    line.AmountCents,
                    change.Currency,
                    nowUtc,
                    change.Plan.Code.Value,
                    nextCharge: true
                )
            )
            .ToList();
        var discountCents = charges.Sum(charge => charge.DiscountCents ?? 0);
        var used = charges.FirstOrDefault(charge => charge.Source is not null);
        return new PlanChangeQuote(
            lines,
            charges.Sum(charge => charge.NetCents),
            savingsCents,
            null,
            discountCents > 0 ? new PlanChangeDiscount(discountCents, used?.Source, used?.Label, used?.Terms) : null
        );
    }

    /// <summary>Precio por Id de add-on o asiento que el pago confirmado aplica a cada extra.</summary>
    /// <param name="cycle">Ciclo nuevo: cada asiento toma su precio guardado de ese ciclo, el mismo que cotizó la vista
    /// previa (PRC-02). Sin ciclo, el de la línea de su tipo.</param>
    public static IReadOnlyDictionary<Guid, Money> ExtraPrices(
        IReadOnlyCollection<PlanChangeLine> lines,
        IEnumerable<SubscriptionSeat> seats,
        string currency,
        BillingCycle? cycle = null
    )
    {
        var prices = new Dictionary<Guid, Money>();
        foreach (var line in lines.Where(line => line.Kind == PlanChangeLineKind.AddOn && line.ReferenceId is not null))
            prices[line.ReferenceId!.Value] = Money.Create(line.UnitAmountCents / 100m, currency).Value;

        var seatUnits = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in lines.Where(line => line.Kind == PlanChangeLineKind.Seats))
            seatUnits.TryAdd(line.Code, line.UnitAmountCents);
        foreach (var seat in seats.Where(seat => seat.Status == SeatStatus.Active))
        {
            var stored = cycle is { } next ? ExtraCycleRepricing.SeatPrice(seat, next, catalog: null) : null;
            // Sin línea = un tipo sin costo: cambia de ciclo a $0, igual que se cobró.
            prices[seat.Id] = stored is not null
                ? Money.Create(stored.Amount, currency).Value
                : Money.Create(seatUnits.GetValueOrDefault(seat.Type.ToString()) / 100m, currency).Value;
        }

        return prices;
    }

    private static PlanChangeQuote BlockedBy(Error error) => new([], 0, 0, error);

    /// <summary>Lo que se ahorra frente a seguir pagando mes a mes lo que paga hoy (precios contratados).</summary>
    private static long Savings(
        TenantSubscription subscription,
        PlanChangeResolution change,
        IEnumerable<TenantAddOn> addOns,
        IEnumerable<SubscriptionSeat> seats,
        long totalCents
    )
    {
        if (subscription.BillingCycle != BillingCycle.Monthly || change.EffectiveCycle != BillingCycle.Yearly)
            return 0;

        var monthly =
            change.CurrentAmountCents
            + addOns.Sum(addOn => Cents(addOn.UnitPrice) * addOn.Quantity)
            + seats.Sum(seat => Cents(seat.UnitPrice));
        return Math.Max(0, monthly * 12 - totalCents);
    }

    private static long Cents(Money money) => (long)Math.Round(money.Amount * 100m, MidpointRounding.AwayFromZero);

    private static string CycleLabel(BillingCycle cycle) =>
        cycle switch
        {
            BillingCycle.Yearly => "yearly",
            BillingCycle.Monthly => "monthly",
            _ => cycle.ToString().ToLowerInvariant(),
        };
}

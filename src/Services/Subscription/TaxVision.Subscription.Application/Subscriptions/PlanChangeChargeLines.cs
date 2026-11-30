using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using TaxVision.Subscription.Application.Subscriptions.Renewals;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.Subscriptions;

/// <summary>
/// PRC-03: las líneas del cobro de un cambio de plan para el recibo. Cada una dice qué es (el nombre comercial del plan
/// o del add-on, o el tipo de asiento), el ciclo nuevo y el período completo que empieza al pagar. Van a precio bruto.
/// </summary>
public static class PlanChangeChargeLines
{
    public static IReadOnlyList<SaaSChargeLine> Of(
        IEnumerable<PlanChangeLine> lines,
        Guid subscriptionId,
        string planName,
        IReadOnlyDictionary<string, string> addOnNames,
        BillingCycle cycle,
        DateTime startUtc,
        string? planNameEs = null,
        IReadOnlyDictionary<string, string>? addOnNamesEs = null
    )
    {
        DateTime? endUtc = cycle == BillingCycle.Custom ? null : cycle.CalculateNext(startUtc);
        return
        [
            .. lines.Select(line =>
                line.Kind switch
                {
                    PlanChangeLineKind.Plan => Line(
                        line,
                        RenewalBundle.PlanTarget,
                        subscriptionId,
                        planName,
                        planNameEs
                    ),
                    PlanChangeLineKind.AddOn => Line(
                        line,
                        RenewalBundle.AddOnTarget,
                        line.ReferenceId,
                        addOnNames.GetValueOrDefault(line.Code),
                        addOnNamesEs?.GetValueOrDefault(line.Code)
                    ),
                    _ => Line(line, RenewalBundle.SeatTarget, null, line.Code),
                }
            ),
        ];

        SaaSChargeLine Line(
            PlanChangeLine line,
            string kind,
            Guid? targetId,
            string? detail,
            string? detailEs = null
        ) =>
            new(
                line.Description,
                line.Quantity,
                line.UnitAmountCents,
                kind,
                targetId,
                startUtc,
                endUtc,
                RenewalBundle.CycleName(cycle),
                detail,
                DetailEs: string.IsNullOrWhiteSpace(detailEs) ? null : detailEs.Trim()
            );
    }
}

using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using TaxVision.PaymentApp.Application.SaaSPayments.Common;
using TaxVision.PaymentApp.Domain.SaaSPayments;

namespace TaxVision.PaymentApp.Tests.Architecture;

/// <summary>
/// Regla del dueño (PRC-03): todo lo que se pueda comprar sale en el recibo con nombre comercial y, si se renueva,
/// con ciclo y período. Un tipo de cobro nuevo no compila su recibo sin decidir en qué grupo va.
/// </summary>
public sealed class SaaSChargeReceiptPolicyTests
{
    [Fact]
    public void Every_saas_payment_type_declares_what_its_receipt_lines_need()
    {
        var undeclared = Enum.GetValues<SaaSPaymentType>().Where(type => !SaaSChargeReceiptPolicy.IsDeclared(type));

        Assert.Empty(undeclared);
    }

    [Fact]
    public void A_periodic_charge_line_needs_a_commercial_name_a_cycle_and_a_period()
    {
        var bare = new SaaSChargeLine("Add-on", 1, 1_000, "AddOn");
        var complete = bare with
        {
            Detail = "Storage +10 GB",
            BillingCycle = "Monthly",
            PeriodStartUtc = DateTime.UtcNow,
            PeriodEndUtc = DateTime.UtcNow.AddMonths(1),
        };

        Assert.Equal(
            ["commercial name", "billing cycle", "period"],
            SaaSChargeReceiptPolicy.Gaps(SaaSPaymentType.AddOnRenewal, [bare])
        );
        Assert.Empty(SaaSChargeReceiptPolicy.Gaps(SaaSPaymentType.AddOnRenewal, [complete]));
        Assert.Empty(SaaSChargeReceiptPolicy.Gaps(SaaSPaymentType.WalletTopUp, []));
    }

    // Las etiquetas genéricas ("Add-on", "Subscription plan") no cuentan como nombre comercial.
    [Fact]
    public void A_line_named_only_by_its_category_has_no_commercial_name()
    {
        var generic = new SaaSChargeLine(
            "Subscription plan",
            1,
            2_900,
            "Plan",
            null,
            DateTime.UtcNow,
            DateTime.UtcNow.AddMonths(1),
            "Monthly"
        );

        Assert.Equal(["commercial name"], SaaSChargeReceiptPolicy.Gaps(SaaSPaymentType.SubscriptionRenewal, [generic]));
    }
}

using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Tests.TestDoubles;

/// <summary>Cobros en cada estado para las acciones del operador sobre un cobro.</summary>
internal static class OperatorCharges
{
    public const string Reason = "Office asked to stop this charge by phone.";

    public static SaaSPayment Pending(SaaSPaymentType type = SaaSPaymentType.SubscriptionRenewal, Guid? tenantId = null)
    {
        var payment = SaaSPayment
            .Create(
                tenantId ?? Guid.NewGuid(),
                IdempotencyKey.Create($"operator-charge-{Guid.NewGuid():N}").Value,
                Money.Create(2900, "USD").Value,
                type,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                StatementDescriptor.Create("TAXVISION SAAS").Value,
                Guid.Empty,
                DateTime.UtcNow
            )
            .Value;
        payment.ClearDomainEvents();
        return payment;
    }

    public static SaaSPayment Failed(
        string failureCode = "card_declined",
        SaaSPaymentType type = SaaSPaymentType.SubscriptionRenewal,
        Guid? tenantId = null
    )
    {
        var payment = Pending(type, tenantId);
        payment.MarkFailed(
            failureCode,
            "Declined.",
            DunningDecision.RetryAt(DateTime.UtcNow.AddHours(6)),
            Guid.Empty,
            DateTime.UtcNow
        );
        payment.ClearDomainEvents();
        return payment;
    }

    public static SaaSPayment Processing()
    {
        var payment = Pending();
        payment.MarkProcessing(Reference(), "processing", null, Guid.Empty, DateTime.UtcNow);
        payment.ClearDomainEvents();
        return payment;
    }

    public static SaaSPayment RequiresAction()
    {
        var payment = Pending();
        payment.MarkRequiresAction("redirect_to_url", "https://example.test/3ds", Guid.Empty, DateTime.UtcNow);
        payment.ClearDomainEvents();
        return payment;
    }

    public static SaaSPayment Succeeded()
    {
        var payment = Processing();
        payment.MarkSucceeded(DateTime.UtcNow, Guid.Empty);
        payment.ClearDomainEvents();
        return payment;
    }

    public static SaaSPayment Cancelled()
    {
        var payment = Pending();
        payment.MarkCancelled("BuyerClosedCheckout", DateTime.UtcNow);
        payment.ClearDomainEvents();
        return payment;
    }

    public static SaaSPayment InState(PaymentStatus status) =>
        status switch
        {
            PaymentStatus.Pending => Pending(),
            PaymentStatus.Processing => Processing(),
            PaymentStatus.RequiresAction => RequiresAction(),
            PaymentStatus.Succeeded => Succeeded(),
            PaymentStatus.Failed => Failed(),
            PaymentStatus.Cancelled => Cancelled(),
            _ => throw new ArgumentOutOfRangeException(nameof(status)),
        };

    private static ExternalPaymentReference Reference() =>
        ExternalPaymentReference.Create(PaymentProviderCode.Stripe, $"pi_operator_{Guid.NewGuid():N}").Value;
}

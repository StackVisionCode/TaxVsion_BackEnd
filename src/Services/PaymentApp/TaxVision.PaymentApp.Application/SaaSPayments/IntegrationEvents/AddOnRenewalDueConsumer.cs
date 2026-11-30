using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.PaymentApp.Application.Billing.Abstractions;
using TaxVision.PaymentApp.Application.SaaSPayments.Commands.ChargeSaaSPayment;
using TaxVision.PaymentApp.Application.SaaSPayments.Common;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.PaymentApp.Application.SaaSPayments.IntegrationEvents;

/// <summary>
/// Consume el intent de renovación de un add-on y lo traduce a un
/// <see cref="ChargeSaaSPaymentCommand"/>. Independiente de la suscripción base y de los
/// seats. El provider sale del <c>TenantBillingPreference</c> del tenant vía
/// <see cref="DunningProviderResolver"/>; antes se hardcodeaba Stripe y los addons de un tenant
/// con PayPal fallaban eternamente.
/// </summary>
public static class AddOnRenewalDueConsumer
{
    public static async Task Handle(
        AddOnRenewalDueIntegrationEvent evt,
        IMessageBus bus,
        ITenantBillingPreferenceProjectionRepository preferences,
        ICorrelationContext correlation,
        ILogger<SaaSPayment> logger,
        CancellationToken ct
    )
    {
        var correlationId = string.IsNullOrWhiteSpace(evt.CorrelationId)
            ? evt.EventId.ToString("N")
            : evt.CorrelationId;

        using (correlation.Push(correlationId))
        {
            var preference = await preferences.GetAsync(evt.TenantId, ct);
            var provider = DunningProviderResolver.Resolve(preference);
            var result = await bus.InvokeAsync<Result<Guid>>(ChargeOf(evt, provider), ct);
            if (result.IsFailure)
            {
                logger.LogError(
                    "ChargeSaaSPayment failed for renewal of add-on {TenantAddOnId} (provider {Provider}): {ErrorCode} — {ErrorMessage}",
                    evt.TenantAddOnId,
                    provider,
                    result.Error.Code,
                    result.Error.Message
                );
            }
        }
    }

    private static ChargeSaaSPaymentCommand ChargeOf(AddOnRenewalDueIntegrationEvent evt, PaymentProviderCode provider)
    {
        var name = string.IsNullOrWhiteSpace(evt.AddOnName) ? null : evt.AddOnName.Trim();
        return new ChargeSaaSPaymentCommand(
            TenantId: evt.TenantId,
            IdempotencyKey: evt.IdempotencyKey,
            AmountCents: evt.AmountCents,
            Currency: evt.Currency,
            Type: SaaSPaymentType.AddOnRenewal,
            TargetAggregateId: evt.TenantAddOnId,
            Provider: provider,
            PayerEmail: SyntheticPayer.EmailFor(evt.TenantId),
            PayerName: null,
            RequestedByUserId: Guid.Empty,
            Lines: [LineOf(evt, name)],
            ConceptDisplayName: name,
            DiscountAmountCents: evt.DiscountAmountCents,
            DiscountSource: evt.DiscountSource,
            DiscountLabel: evt.DiscountLabel,
            DiscountTerms: evt.DiscountTerms
        );
    }

    /// <summary>PRC-03: el add-on con su nombre, unidades (si el bruto se reparte exacto), ciclo y período.
    /// Sin nombre (evento viejo), "Add-on"; nunca el código interno.</summary>
    private static SaaSChargeLine LineOf(AddOnRenewalDueIntegrationEvent evt, string? name)
    {
        var gross = evt.AmountCents + (evt.DiscountAmountCents ?? 0);
        var quantity = evt.Quantity is > 1 && gross % evt.Quantity.Value == 0 ? evt.Quantity.Value : 1;
        return new SaaSChargeLine(
            name ?? "Add-on",
            quantity,
            gross / quantity,
            "AddOn",
            evt.TenantAddOnId,
            evt.PeriodStartUtc,
            evt.PeriodEndUtc,
            evt.BillingCycle,
            name,
            evt.DiscountAmountCents,
            string.IsNullOrWhiteSpace(evt.AddOnNameEs) ? null : evt.AddOnNameEs.Trim()
        );
    }
}

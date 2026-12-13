using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using BuildingBlocks.Platform;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Auth.Application.Abstractions;
using Wolverine;

namespace TaxVision.Auth.Application.Subscriptions.IntegrationEvents;

/// <summary>
/// F59: un cobro confirmado manda su recibo por correo al admin principal, con el enlace al historial de cobros del
/// Account. No pasa por el estado de la suscripción: pagar una recarga no reactiva una oficina suspendida.
/// </summary>
public static class ChargeReceiptEmailConsumer
{
    /// <summary>Historial de cobros del Account, donde se baja el PDF.</summary>
    public const string AccountBillingPath = "/account/billing";

    public static async Task Handle(
        SaaSPaymentSucceededIntegrationEvent evt,
        IUserRepository users,
        IMessageBus bus,
        IPlatformSettings platform,
        ICorrelationContext correlation,
        ILogger<SaaSPaymentSucceededIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        if (!evt.EmailReceipt)
            return;

        var correlationId = string.IsNullOrWhiteSpace(evt.CorrelationId)
            ? evt.EventId.ToString("N")
            : evt.CorrelationId;

        using (correlation.Push(correlationId))
        {
            var admin = await users.GetPrimaryAdminAsync(evt.TenantId, ct);
            if (admin is null)
            {
                logger.LogWarning(
                    "No primary admin to send the receipt of charge {SaaSPaymentId} of tenant {TenantId}.",
                    evt.SaaSPaymentId,
                    evt.TenantId
                );
                return;
            }

            var billingUrl = platform.Current.LandingUrl(AccountBillingPath);
            var discounted = evt.DiscountAmountCents is > 0;

            bus.TenantId = PlatformTenant.Id.ToString();
            await bus.PublishAsync(
                new TenantSubscriptionEmailRequestedIntegrationEvent
                {
                    TenantId = evt.TenantId,
                    Email = admin.Email,
                    FirstName = admin.Name,
                    Status = "Active",
                    Reason = SaaSPaymentSucceededIntegrationEvent.EmailReason,
                    RenewUrl = billingUrl,
                    ManageUrl = billingUrl,
                    ReceiptUrl = billingUrl,
                    Amount = ChargeAmountFormat.Format(evt.AmountPaidCents, evt.Currency),
                    DateChargedAtUtc = evt.PaidAtUtc,
                    SaaSPaymentId = evt.SaaSPaymentId,
                    PaymentType = evt.PaymentType,
                    Quantity = evt.Quantity,
                    ItemDescription = evt.ConceptDisplayName,
                    DiscountAmount = discounted
                        ? ChargeAmountFormat.Format(evt.DiscountAmountCents!.Value, evt.Currency)
                        : null,
                    DiscountLabel = discounted ? evt.DiscountLabel : null,
                    CorrelationId = correlationId,
                }
            );
        }
    }
}

using BuildingBlocks.Messaging.SmsIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Sms.Application.Messages.Commands;
using TaxVision.Sms.Application.Providers;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.Webhooks;
using Wolverine;

namespace TaxVision.Sms.Application.Webhooks;

/// <summary>Aplicar un estado del proveedor y avisarlo: igual por webhook, por conciliación y al aceptar el envío.</summary>
internal static class SmsDeliveryOutcome
{
    /// <summary>
    /// Un estado que no aplica (mensaje ya avanzado) no cambia nada: el dominio lo rechaza. Si trae precio, lo guarda
    /// como coste real. Devuelve true si cambió el coste.
    /// </summary>
    public static bool Apply(SmsMessage message, SmsDeliveryUpdate update, DateTime nowUtc)
    {
        _ = update.Status switch
        {
            SmsCanonicalStatus.Delivered => message.MarkDelivered(nowUtc),
            SmsCanonicalStatus.Failed => message.MarkFailed(nowUtc, update.FailureCode, update.FailureReason),
            SmsCanonicalStatus.Undeliverable => message.MarkUndeliverable(
                nowUtc,
                update.FailureCode,
                update.FailureReason
            ),
            SmsCanonicalStatus.Accepted => message.MarkAccepted(
                message.ProviderMessageId ?? update.ProviderMessageId,
                nowUtc
            ),
            _ => Result.Success(),
        };
        return update.Price is { } price && message.RecordProviderCost(price, update.PriceCurrency, nowUtc);
    }

    public static SmsDeliveryUpdate ToUpdate(PendingDeliveryReceipt receipt) =>
        new(
            receipt.ProviderMessageId,
            receipt.EventType,
            Enum.Parse<SmsCanonicalStatus>(receipt.CanonicalStatus),
            receipt.FailureCode,
            receipt.FailureReason
        );

    /// <summary>Avisa el estado actual del mensaje. Se llama después de guardar y solo si cambió.</summary>
    public static async Task PublishAsync(IMessageBus bus, SmsMessage message)
    {
        bus.TenantId = message.TenantId.ToString();
        if (message.Status == SmsMessageStatus.Accepted)
            await PublishAcceptedAsync(bus, message);
        else if (message.Status == SmsMessageStatus.Delivered)
            await bus.PublishAsync(
                new SmsMessageDeliveredIntegrationEvent
                {
                    TenantId = message.TenantId,
                    CorrelationId = message.CorrelationId,
                    MessageId = message.Id,
                    CustomerId = message.CustomerId,
                    SourceContext = message.SourceContext,
                    ProviderMessageId = message.ProviderMessageId,
                }
            );
        else if (message.Status is SmsMessageStatus.Failed or SmsMessageStatus.Undeliverable)
        {
            await bus.PublishAsync(
                new SmsMessageFailedIntegrationEvent
                {
                    TenantId = message.TenantId,
                    CorrelationId = message.CorrelationId,
                    MessageId = message.Id,
                    CustomerId = message.CustomerId,
                    SourceContext = message.SourceContext,
                    ProviderMessageId = message.ProviderMessageId,
                    FailureCode = message.FailureCode,
                }
            );
            // PW-18: si el proveedor lo había aceptado pudo cobrarse; el Wallet decide por la hora si lo devuelve.
            if (message.AcceptedAtUtc is not null)
                await bus.PublishAsync(
                    new RefundUndeliveredSmsCommand(
                        message.TenantId,
                        message.BatchId,
                        message.Id,
                        message.FailedAtUtc ?? message.UpdatedAtUtc
                    )
                );
        }
    }

    public static async Task PublishAcceptedAsync(IMessageBus bus, SmsMessage message)
    {
        await bus.PublishAsync(
            new SmsMessageAcceptedIntegrationEvent
            {
                TenantId = message.TenantId,
                CorrelationId = message.CorrelationId,
                MessageId = message.Id,
                CustomerId = message.CustomerId,
                SourceContext = message.SourceContext,
                ProviderMessageId = message.ProviderMessageId,
            }
        );

        // Aceptado = enviado. Solo se avisa si lo envió una persona del staff.
        if (message.SentByUserId is { } sentByUserId)
            await bus.PublishAsync(
                new SmsMessageSentIntegrationEvent
                {
                    TenantId = message.TenantId,
                    CorrelationId = message.CorrelationId,
                    MessageId = message.Id,
                    CustomerId = message.CustomerId,
                    SentByUserId = sentByUserId,
                }
            );
    }
}

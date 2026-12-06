using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Application.SaaSPayments.Commands.ProcessProviderWebhook;
using TaxVision.PaymentApp.Domain.Webhooks;
using Wolverine;

namespace TaxVision.PaymentApp.Application.Admin.Commands;

/// <summary>
/// Reprocesa un webhook fallido o rechazado (NEW-PAY-11): corre otra vez el payload guardado, que se verificó al
/// recibirlo, por la misma tubería del webhook. No acepta cuerpo nuevo ni vuelve a verificar la firma.
/// </summary>
public sealed record ReprocessWebhookEventByOperatorCommand(
    Guid WebhookEventId,
    string? Reason,
    string? TicketId,
    string IdempotencyKey,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Estado del evento tras el reproceso. Sin payload crudo ni cabecera de firma.</summary>
public sealed record WebhookReprocessAdminResponse(
    Guid WebhookEventId,
    string ProviderCode,
    string ProviderEventId,
    string EventType,
    string Status,
    string? ProcessingError,
    DateTime? ProcessedAtUtc,
    Guid? PaymentId
);

public static class ReprocessWebhookEventByOperatorHandler
{
    private const int MaxErrorLength = 500;

    public static readonly Error NotFound = new("WebhookEvent.NotFound", "The webhook event does not exist.");

    public static async Task<Result<WebhookReprocessAdminResponse>> Handle(
        ReprocessWebhookEventByOperatorCommand command,
        IWebhookEventRepository webhookEvents,
        IPaymentAdapterFactory providerFactory,
        ISaaSPaymentRepository payments,
        IPaymentAuditLogWriter audit,
        IUnitOfWork unitOfWork,
        IPaymentAppMetrics metrics,
        IPaymentAttemptThrottle throttle,
        ICorrelationContext correlation,
        IMessageBus bus,
        ILogger<WebhookEvent> logger,
        CancellationToken ct
    )
    {
        var reason = OperatorChargeAction.Validate(command.Reason, command.TicketId);
        if (reason.IsFailure)
            return Result.Failure<WebhookReprocessAdminResponse>(reason.Error);

        var webhookEvent = await webhookEvents.GetByIdAsync(command.WebhookEventId, ct);
        if (webhookEvent is null)
            return Result.Failure<WebhookReprocessAdminResponse>(NotFound);

        IPaymentProvider adapter;
        try
        {
            adapter = providerFactory.Resolve(webhookEvent.ProviderCode);
        }
        catch (InvalidOperationException)
        {
            return Result.Failure<WebhookReprocessAdminResponse>(
                new Error("PaymentProvider.NotConfigured", "The selected payment provider is not configured.")
            );
        }

        var before = webhookEvent.Status;
        var prepared = webhookEvent.PrepareOperatorReprocess(command.IdempotencyKey);
        if (prepared.IsFailure)
            return Result.Failure<WebhookReprocessAdminResponse>(prepared.Error);
        // Misma petición repetida: devuelve el estado actual sin reprocesar ni otro registro.
        if (!prepared.Value)
            return Result.Success(Map(webhookEvent));

        var operatorAudit = PaymentAppOperatorAudit.Build(
            command.Operator,
            PaymentAppOperatorAudit.WebhookReprocessed,
            PaymentAppOperatorAudit.WebhookEventResource,
            webhookEvent.Id.ToString(),
            after: new
            {
                Provider = webhookEvent.ProviderCode.ToString(),
                webhookEvent.EventType,
                Before = before.ToString(),
            },
            reason: reason.Value,
            ticketId: command.TicketId
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<WebhookReprocessAdminResponse>(operatorAudit.Error);

        // Guardar antes de publicar: la petición queda registrada aunque la tubería falle después.
        await unitOfWork.SaveChangesAsync(ct);
        await PaymentAppOperatorAudit.PublishAsync(bus, operatorAudit.Value);

        var nowUtc = DateTime.UtcNow;
        var verification = new WebhookVerificationResult(
            webhookEvent.ProviderEventId,
            webhookEvent.EventType,
            webhookEvent.RawPayload
        );
        var applied = await ProcessProviderWebhookHandler.ApplyVerifiedAsync(
            webhookEvent.ProviderCode,
            webhookEvent.RawPayload,
            new VerifiedWebhook(adapter, verification, webhookEvent, nowUtc),
            payments,
            audit,
            unitOfWork,
            metrics,
            throttle,
            correlation,
            logger,
            ct
        );

        logger.LogInformation(
            "Operator reprocessed {Provider} webhook {WebhookEventId}: {Before} -> {Status}.",
            webhookEvent.ProviderCode,
            webhookEvent.Id,
            before,
            webhookEvent.Status
        );

        // Con throttle el evento queda Failed y se puede volver a pedir más tarde.
        return applied.IsFailure && applied.Error.Code == ProcessProviderWebhookHandler.WebhookThrottledCode
            ? Result.Failure<WebhookReprocessAdminResponse>(applied.Error)
            : Result.Success(Map(webhookEvent));
    }

    private static WebhookReprocessAdminResponse Map(WebhookEvent webhookEvent) =>
        new(
            webhookEvent.Id,
            webhookEvent.ProviderCode.ToString(),
            webhookEvent.ProviderEventId,
            webhookEvent.EventType,
            webhookEvent.Status.ToString(),
            webhookEvent.ProcessingError is { Length: > MaxErrorLength } error
                ? error[..MaxErrorLength]
                : webhookEvent.ProcessingError,
            webhookEvent.ProcessedAtUtc,
            webhookEvent.RelatedSaaSPaymentId
        );
}

using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Application.Common;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Domain.Audit;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using Wolverine;

namespace TaxVision.PaymentApp.Application.Admin.Commands;

/// <summary>Cancela un cobro pendiente de cualquier oficina (NEW-PAY-04). La regla la decide el agregado.</summary>
public sealed record CancelSaaSPaymentByOperatorCommand(
    Guid PaymentId,
    string? Reason,
    string? TicketId,
    string IdempotencyKey,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class CancelSaaSPaymentByOperatorHandler
{
    public static async Task<Result<SaaSPaymentAdminDetailResponse>> Handle(
        CancelSaaSPaymentByOperatorCommand command,
        ISaaSPaymentRepository payments,
        IPaymentAuditLogWriter audit,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = OperatorChargeAction.Validate(command.Reason, command.TicketId);
        if (reason.IsFailure)
            return Result.Failure<SaaSPaymentAdminDetailResponse>(reason.Error);

        var payment = await payments.GetByIdAsync(command.PaymentId, ct);
        if (payment is null)
            return Result.Failure<SaaSPaymentAdminDetailResponse>(OperatorChargeAction.NotFound);

        var before = payment.Status;
        var nowUtc = DateTime.UtcNow;
        var cancelled = payment.CancelPendingByOperator(command.IdempotencyKey, command.ActorUserId, nowUtc);
        if (cancelled.IsFailure)
            return Result.Failure<SaaSPaymentAdminDetailResponse>(cancelled.Error);
        // Misma petición repetida: devuelve el estado actual sin otro registro.
        if (!cancelled.Value)
            return Result.Success(GetSaaSPaymentAdminDetailHandler.Map(payment));

        var operatorAudit = PaymentAppOperatorAudit.Build(
            command.Operator,
            PaymentAppOperatorAudit.PaymentCancelled,
            PaymentAppOperatorAudit.SaaSPaymentResource,
            payment.Id.ToString(),
            targetTenantId: payment.TenantId,
            after: new { Before = before.ToString(), After = payment.Status.ToString() },
            reason: reason.Value,
            ticketId: command.TicketId
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<SaaSPaymentAdminDetailResponse>(operatorAudit.Error);

        await AuditEntryFactory.AppendAsync(
            audit,
            payment.TenantId,
            nameof(SaaSPayment),
            payment.Id,
            PaymentAuditAction.SaaSPaymentCancelled,
            command.ActorUserId,
            correlation.CorrelationId,
            before: new { Status = before },
            after: new { payment.Status, payment.FailureCode },
            reason.Value,
            nowUtc,
            ct
        );

        // Guardar antes de publicar: el registro del operador sale con la cancelación.
        await unitOfWork.SaveChangesAsync(ct);
        await PaymentAppOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(GetSaaSPaymentAdminDetailHandler.Map(payment));
    }
}

/// <summary>Validaciones comunes de las acciones del operador sobre un cobro.</summary>
public static class OperatorChargeAction
{
    public static readonly Error NotFound = new("SaaSPayment.NotFound", "The payment does not exist.");

    /// <summary>Motivo de 10 a 500 caracteres y ticket opcional bien formado.</summary>
    public static Result<string> Validate(string? reason, string? ticketId)
    {
        var parsed = PlatformReason.Create(reason);
        if (parsed.IsFailure)
            return Result.Failure<string>(parsed.Error);

        return PaymentAppOperatorAudit.IsValidTicketId(ticketId)
            ? Result.Success(parsed.Value.Value)
            : Result.Failure<string>(PaymentAppOperatorAudit.InvalidTicketId);
    }
}

using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Application.Common;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Domain.Audit;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using Wolverine;

namespace TaxVision.PaymentApp.Application.Admin.Commands;

/// <summary>Pone o quita la retención legal de un cobro (NEW-PAY-06). Fija un valor: repetir no cambia nada.</summary>
public sealed record SetSaaSPaymentLegalHoldCommand(
    Guid PaymentId,
    bool Enabled,
    string? Reason,
    string? TicketId,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class SetSaaSPaymentLegalHoldHandler
{
    public static async Task<Result<SaaSPaymentAdminDetailResponse>> Handle(
        SetSaaSPaymentLegalHoldCommand command,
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

        var before = payment.IsLegalHeld;
        var nowUtc = DateTime.UtcNow;
        var changed = payment.SetLegalHold(command.Enabled, command.ActorUserId, nowUtc);
        if (changed.IsFailure)
            return Result.Failure<SaaSPaymentAdminDetailResponse>(changed.Error);
        if (before == payment.IsLegalHeld)
            return Result.Success(GetSaaSPaymentAdminDetailHandler.Map(payment));

        var operatorAudit = PaymentAppOperatorAudit.Build(
            command.Operator,
            PaymentAppOperatorAudit.LegalHoldChanged,
            PaymentAppOperatorAudit.SaaSPaymentResource,
            payment.Id.ToString(),
            targetTenantId: payment.TenantId,
            after: new { LegalHold = payment.IsLegalHeld },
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
            payment.IsLegalHeld
                ? PaymentAuditAction.SaaSPaymentLegalHoldSet
                : PaymentAuditAction.SaaSPaymentLegalHoldCleared,
            command.ActorUserId,
            correlation.CorrelationId,
            before: new { LegalHold = before },
            after: new { LegalHold = payment.IsLegalHeld },
            reason.Value,
            nowUtc,
            ct
        );

        await unitOfWork.SaveChangesAsync(ct);
        await PaymentAppOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(GetSaaSPaymentAdminDetailHandler.Map(payment));
    }
}

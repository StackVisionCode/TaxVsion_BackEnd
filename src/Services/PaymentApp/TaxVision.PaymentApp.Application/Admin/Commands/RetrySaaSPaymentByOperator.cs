using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Application.Common;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Application.SaaSPayments.Commands.ExecuteSaaSPaymentCharge;
using TaxVision.PaymentApp.Application.SaaSPayments.Common;
using TaxVision.PaymentApp.Domain.Audit;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using Wolverine;

namespace TaxVision.PaymentApp.Application.Admin.Commands;

/// <summary>
/// Reintenta ahora un cobro fallido o pendiente (NEW-PAY-05): mismo monto, método por defecto de la oficina. El cobro
/// sale por el comando de siempre, así que el éxito genera el recibo habitual. Si falló por falta de método, solo con
/// un método por defecto puesto después del fallo.
/// </summary>
public sealed record RetrySaaSPaymentByOperatorCommand(
    Guid PaymentId,
    string? Reason,
    string? TicketId,
    string IdempotencyKey,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class RetrySaaSPaymentByOperatorHandler
{
    public static async Task<Result<SaaSPaymentAdminDetailResponse>> Handle(
        RetrySaaSPaymentByOperatorCommand command,
        ISaaSPaymentRepository payments,
        ITenantProviderCustomerRepository providerCustomers,
        IPaymentAdapterFactory providerFactory,
        IPaymentAuditLogWriter audit,
        IUnitOfWork unitOfWork,
        IPaymentAppMetrics metrics,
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
        // Desde cuándo tiene la oficina su método por defecto: decide si un fallo por falta de método se reintenta.
        var customer = await providerCustomers.GetByTenantAndProviderAsync(payment.TenantId, payment.ProviderCode, ct);
        var prepared = payment.PrepareForOperatorRetry(
            command.IdempotencyKey,
            command.ActorUserId,
            nowUtc,
            customer?.GetDefaultMethod()?.EffectiveDefaultSinceUtc
        );
        if (prepared.IsFailure)
            return Result.Failure<SaaSPaymentAdminDetailResponse>(prepared.Error);
        // Misma petición repetida: no se cobra otra vez.
        if (!prepared.Value)
            return Result.Success(GetSaaSPaymentAdminDetailHandler.Map(payment));

        var operatorAudit = PaymentAppOperatorAudit.Build(
            command.Operator,
            PaymentAppOperatorAudit.RetryRequested,
            PaymentAppOperatorAudit.SaaSPaymentResource,
            payment.Id.ToString(),
            targetTenantId: payment.TenantId,
            after: new
            {
                Before = before.ToString(),
                payment.Amount.AmountCents,
                payment.Amount.Currency,
            },
            reason: reason.Value,
            ticketId: command.TicketId
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<SaaSPaymentAdminDetailResponse>(operatorAudit.Error);

        metrics.RecordAttempted(payment.ProviderCode.ToString(), payment.Type.ToString());
        var adapter = providerFactory.Resolve(payment.ProviderCode);
        var payer = await SaaSPaymentChargeOutcome.ResolvePayerAsync(payment.TenantId, providerCustomers, adapter, ct);
        // Sin método por defecto el cobro vuelve a fallar aquí, sin llamar al proveedor.
        if (payer.IsFailure)
            SaaSPaymentChargeOutcome.FailPayment(
                payment,
                payer.Error,
                command.ActorUserId,
                DunningPolicy.Decide(payment, nowUtc),
                metrics
            );

        await AuditEntryFactory.AppendAsync(
            audit,
            payment.TenantId,
            nameof(SaaSPayment),
            payment.Id,
            PaymentAuditAction.SaaSPaymentRetriedByOperator,
            command.ActorUserId,
            correlation.CorrelationId,
            before: new { Status = before },
            after: new
            {
                payment.Status,
                payment.FailureCode,
                payment.Amount.AmountCents,
            },
            reason.Value,
            nowUtc,
            ct
        );

        // Guardar antes de publicar: fila, comando de cobro y registro salen juntos (outbox).
        await unitOfWork.SaveChangesAsync(ct);
        if (payer.IsSuccess)
            await bus.PublishAsync(
                new ExecuteSaaSPaymentChargeCommand(
                    payment.TenantId,
                    payment.Id,
                    SaaSPaymentChargeStrategy.Authorize,
                    payer.Value.Method.Token,
                    payer.Value.Customer.Token,
                    command.ActorUserId,
                    correlation.CorrelationId
                )
            );
        await PaymentAppOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(GetSaaSPaymentAdminDetailHandler.Map(payment));
    }
}

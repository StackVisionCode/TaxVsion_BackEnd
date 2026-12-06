using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Codes.Application.Abstractions;
using TaxVision.Codes.Application.Platform;
using TaxVision.Codes.Application.Reservations.CommitReservation;
using TaxVision.Codes.Application.Reservations.LateCommitReviews;
using Wolverine;
using Wolverine.Attributes;

namespace TaxVision.Growth.Api.LateCommitReviews;

/// <summary>GRW-1: orquesta <see cref="ForceCommitLateReservationCommand"/> sin transacción propia: el commit corre con
/// el tenant de la reserva y en su transacción; la revisión se cierra en otra.</summary>
public static class ForceCommitLateReservationHandler
{
    public const string PaymentNotConfirmedCode = "Codes.LateCommitReview.PaymentNotConfirmed";

    // Sin transacción: cada paso abre la suya; el commit corre con el tenant de la reserva. Con sello de operador
    // devuelve además el registro de auditoría, que Wolverine publica en cascada.
    [NonTransactional]
    public static async Task<(
        Result<ForceCommitLateReservationResponse> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        ForceCommitLateReservationCommand command,
        IMessageBus bus,
        ILateCommitReviewRepository reviews,
        CancellationToken ct
    )
    {
        // Solo lo pide un operador: el motivo es obligatorio.
        if (BuildingBlocks.Platform.OperatorAudit.PlatformReason.Create(command.Reason).IsFailure)
            return (
                Result.Failure<ForceCommitLateReservationResponse>(
                    BuildingBlocks.Platform.OperatorAudit.PlatformReason.Invalid
                ),
                null
            );

        var target = await reviews.FindTargetAsync(command.ReviewId, ct);
        if (target is null)
            return Failure("Codes.LateCommitReview.NotFound", "Late commit review was not found.");

        if (target.ResolvedAtUtc is not null)
            return Failure("Codes.LateCommitReview.AlreadyResolved", "This late commit review is already resolved.");

        // Se arma antes del commit: si no se puede auditar, no se toca nada.
        var audit = CodesOperatorAudit.Build(
            command.Operator,
            CodesOperatorAudit.LateReservationForceCommitted,
            CodesOperatorAudit.CodeReservationResource,
            target.CodeReservationId.ToString(),
            target.TenantId,
            new { command.ReviewId },
            command.Reason
        );
        if (audit.IsFailure)
            return (Result.Failure<ForceCommitLateReservationResponse>(audit.Error), null);

        var callerTenant = bus.TenantId;
        Result<CommitReservationResponse> committed;
        try
        {
            bus.TenantId = target.TenantId.ToString();
            committed = await bus.InvokeAsync<Result<CommitReservationResponse>>(
                new CommitReservationCommand(
                    target.TenantId,
                    target.CodeReservationId,
                    target.PaymentSource,
                    target.RelatedPaymentId,
                    target.SnapshotHash,
                    target.SourceEventId,
                    $"late-commit-review:{target.ReviewId:N}"
                ),
                ct
            );
        }
        finally
        {
            bus.TenantId = callerTenant;
        }

        if (committed.IsFailure)
            return committed.Error.Code == CommitReservationHandler.LateCommitPendingReviewCode
                ? Failure(
                    PaymentNotConfirmedCode,
                    "The payment owner does not confirm this payment; the review stays pending."
                )
                : (Result.Failure<ForceCommitLateReservationResponse>(committed.Error), null);

        var resolved = await bus.InvokeAsync<Result>(
            new ResolveLateCommitReviewCommand(
                command.ReviewId,
                command.ActorUserId,
                command.Reason,
                committed.Value.RedemptionId
            ),
            ct
        );
        return resolved.IsFailure
            ? (Result.Failure<ForceCommitLateReservationResponse>(resolved.Error), null)
            : (
                Result.Success(
                    new ForceCommitLateReservationResponse(
                        command.ReviewId,
                        target.CodeReservationId,
                        committed.Value.RedemptionId
                    )
                ),
                audit.Value
            );
    }

    private static (
        Result<ForceCommitLateReservationResponse> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    ) Failure(string code, string message) =>
        (Result.Failure<ForceCommitLateReservationResponse>(new Error(code, message)), null);
}

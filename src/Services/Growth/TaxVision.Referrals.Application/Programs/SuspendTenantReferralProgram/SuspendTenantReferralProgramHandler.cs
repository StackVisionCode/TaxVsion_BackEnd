using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Referrals.Application.Abstractions;
using TaxVision.Referrals.Application.Common;
using TaxVision.Referrals.Application.Platform;
using TaxVision.Referrals.Application.Programs.Common;

namespace TaxVision.Referrals.Application.Programs.SuspendTenantReferralProgram;

/// <summary>
/// Suspende el programa: deja de aceptar códigos y atribuciones nuevos. Los premios ya solicitados
/// y las atribuciones existentes no se tocan (cada premio congela su propio snapshot).
/// </summary>
public static class SuspendTenantReferralProgramHandler
{
    private const string Operation = "Referrals.SuspendTenantReferralProgram.v1";

    /// <summary>Con sello de operador devuelve además el registro de auditoría; Wolverine lo publica en cascada.</summary>
    public static async Task<(
        Result<TenantReferralProgramResult> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        SuspendTenantReferralProgramCommand command,
        IReferralProgramRepository programs,
        IReferralIdempotencyExecutor idempotency,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        PlatformOperatorActionRecordedIntegrationEvent? operatorAudit = null;
        var result = await SuspendAsync(command, programs, idempotency, timeProvider, a => operatorAudit = a, ct);
        return (result, result.IsSuccess ? operatorAudit : null);
    }

    private static async Task<Result<TenantReferralProgramResult>> SuspendAsync(
        SuspendTenantReferralProgramCommand command,
        IReferralProgramRepository programs,
        IReferralIdempotencyExecutor idempotency,
        TimeProvider timeProvider,
        Action<PlatformOperatorActionRecordedIntegrationEvent?> onAudit,
        CancellationToken ct
    )
    {
        var actor = ApplicationGuards.EnsureActor(command.ActorUserId);
        if (actor.IsFailure)
            return Result.Failure<TenantReferralProgramResult>(actor.Error);

        var reason = ReferralsOperatorAudit.RequireReason(command.Operator, command.Reason);
        if (reason.IsFailure)
            return Result.Failure<TenantReferralProgramResult>(reason.Error);

        if (command.ProgramId == Guid.Empty)
        {
            return Result.Failure<TenantReferralProgramResult>(
                new Error("ReferralProgram.InvalidProgram", "ProgramId is required.")
            );
        }

        var fingerprint = CanonicalPayloadFingerprint.Compute(command.ProgramId, command.ActorUserId);

        return await idempotency.ExecuteAsync(
            PlatformTenant.Id,
            Operation,
            command.ProgramId,
            command.IdempotencyKey,
            fingerprint,
            async operationCt =>
            {
                var program = await programs.GetOwnedByIdAsync(PlatformTenant.Id, command.ProgramId, operationCt);
                if (program is null)
                {
                    return Result.Failure<TenantReferralProgramResult>(
                        new Error("ReferralProgram.NotFound", "The platform-owned referral program was not found.")
                    );
                }

                var suspended = program.Suspend(command.ActorUserId, timeProvider.GetUtcNow().UtcDateTime);
                if (suspended.IsFailure)
                    return Result.Failure<TenantReferralProgramResult>(suspended.Error);

                var audit = ReferralsOperatorAudit.ForProgram(
                    command.Operator,
                    ReferralsOperatorAudit.ProgramSuspended,
                    program,
                    command.Reason
                );
                if (audit.IsFailure)
                    return Result.Failure<TenantReferralProgramResult>(audit.Error);

                onAudit(audit.Value);
                return Result.Success(TenantReferralProgramResult.From(program));
            },
            ct
        );
    }
}

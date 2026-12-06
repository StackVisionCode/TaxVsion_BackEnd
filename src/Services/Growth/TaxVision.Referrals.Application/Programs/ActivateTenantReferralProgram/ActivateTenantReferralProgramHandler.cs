using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Referrals.Application.Abstractions;
using TaxVision.Referrals.Application.Common;
using TaxVision.Referrals.Application.Platform;
using TaxVision.Referrals.Application.Programs.Common;

namespace TaxVision.Referrals.Application.Programs.ActivateTenantReferralProgram;

public static class ActivateTenantReferralProgramHandler
{
    private const string Operation = "Referrals.ActivateTenantReferralProgram.v1";

    /// <summary>Con sello de operador devuelve además el registro de auditoría; Wolverine lo publica en cascada.</summary>
    public static async Task<(
        Result<TenantReferralProgramResult> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        ActivateTenantReferralProgramCommand command,
        IReferralProgramRepository programs,
        IReferralIdempotencyExecutor idempotency,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        PlatformOperatorActionRecordedIntegrationEvent? operatorAudit = null;
        var result = await ActivateAsync(command, programs, idempotency, timeProvider, a => operatorAudit = a, ct);
        return (result, result.IsSuccess ? operatorAudit : null);
    }

    private static async Task<Result<TenantReferralProgramResult>> ActivateAsync(
        ActivateTenantReferralProgramCommand command,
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
            return Failure("ReferralProgram.InvalidProgram", "ProgramId is required.");
        }

        var fingerprint = CanonicalPayloadFingerprint.Compute(command.ProgramId, command.ActorUserId);

        // Los programs T2T son platform-owned (ver GetOwnedByIdAsync abajo con PlatformTenant.Id).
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
                    return Failure("ReferralProgram.NotFound", "The platform-owned referral program was not found.");
                }

                var activated = program.Activate(command.ActorUserId, timeProvider.GetUtcNow().UtcDateTime);
                if (activated.IsFailure)
                    return Result.Failure<TenantReferralProgramResult>(activated.Error);

                var audit = ReferralsOperatorAudit.ForProgram(
                    command.Operator,
                    ReferralsOperatorAudit.ProgramActivated,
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

    private static Result<TenantReferralProgramResult> Failure(string code, string message) =>
        Result.Failure<TenantReferralProgramResult>(new Error(code, message));
}

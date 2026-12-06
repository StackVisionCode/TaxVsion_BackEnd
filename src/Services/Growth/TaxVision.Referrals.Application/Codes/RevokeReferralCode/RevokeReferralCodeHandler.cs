using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Referrals.Application.Abstractions;
using TaxVision.Referrals.Application.Common;
using TaxVision.Referrals.Application.Platform;
using TaxVision.Referrals.Domain.Codes;

namespace TaxVision.Referrals.Application.Codes.RevokeReferralCode;

/// <summary>
/// El PlatformAdmin revoca el código de una oficina (p. ej. por abuso) SIN reemplazarlo: deja de validar y de atribuir.
/// Los referidos ya atribuidos conservan su premio. El tenant dueño debe estar en contexto (lo fija el controlador).
/// </summary>
public sealed record RevokeReferralCodeCommand(
    Guid OwnerTenantId,
    Guid CodeId,
    string Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public sealed record RevokeReferralCodeResult(Guid CodeId, ReferralCodeStatus Status);

public static class RevokeReferralCodeHandler
{
    /// <summary>Con sello de operador devuelve además el registro de auditoría; Wolverine lo publica en cascada.</summary>
    public static async Task<(
        Result<RevokeReferralCodeResult> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        RevokeReferralCodeCommand command,
        IReferralCodeRepository codes,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        PlatformOperatorActionRecordedIntegrationEvent? operatorAudit = null;
        var result = await RevokeAsync(command, codes, unitOfWork, timeProvider, a => operatorAudit = a, ct);
        return (result, result.IsSuccess ? operatorAudit : null);
    }

    private static async Task<Result<RevokeReferralCodeResult>> RevokeAsync(
        RevokeReferralCodeCommand command,
        IReferralCodeRepository codes,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        Action<PlatformOperatorActionRecordedIntegrationEvent?> onAudit,
        CancellationToken ct
    )
    {
        var actor = ApplicationGuards.EnsureActor(command.ActorUserId);
        if (actor.IsFailure)
            return Result.Failure<RevokeReferralCodeResult>(actor.Error);

        // Solo lo pide un operador: motivo de 10 a 500.
        var parsed = PlatformReason.Create(command.Reason);
        if (parsed.IsFailure)
            return Result.Failure<RevokeReferralCodeResult>(parsed.Error);
        var reason = parsed.Value.Value;

        var code = await codes.GetOwnedByIdAsync(command.OwnerTenantId, command.CodeId, ct);
        if (code is null)
        {
            return Result.Failure<RevokeReferralCodeResult>(
                new Error("ReferralCode.NotFound", "The referral code does not exist.")
            );
        }

        var revoked = code.Revoke(reason, command.ActorUserId, timeProvider.GetUtcNow().UtcDateTime);
        if (revoked.IsFailure)
            return Result.Failure<RevokeReferralCodeResult>(revoked.Error);

        var audit = ReferralsOperatorAudit.Build(
            command.Operator,
            ReferralsOperatorAudit.CodeRevoked,
            ReferralsOperatorAudit.ReferralCodeResource,
            code.Id.ToString(),
            command.OwnerTenantId,
            new { Status = code.Status.ToString() },
            reason
        );
        if (audit.IsFailure)
            return Result.Failure<RevokeReferralCodeResult>(audit.Error);

        await unitOfWork.SaveChangesAsync(ct);
        onAudit(audit.Value);
        return Result.Success(new RevokeReferralCodeResult(code.Id, code.Status));
    }
}

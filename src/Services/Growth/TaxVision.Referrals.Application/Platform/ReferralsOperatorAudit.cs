using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Referrals.Domain.Programs;

namespace TaxVision.Referrals.Application.Platform;

/// <summary>
/// V2-F2-L06: acciones de operador sobre referidos que Growth registra en la auditoría de plataforma. Solo
/// con el sello del comando. Application no conoce el bus: el handler devuelve el registro junto al resultado y
/// Wolverine lo publica por el outbox del mismo mensaje. Una repetición idempotente no corre el cuerpo y no lo repite.
/// </summary>
public static class ReferralsOperatorAudit
{
    public const string SourceService = "Growth";
    public const string ReferralCodeResource = "ReferralCode";
    public const string ReferralProgramResource = "ReferralProgram";
    public const string FraudReviewResource = "ReferralFraudReview";
    public const string RewardCaseResource = "ReferralRewardCase";
    public const string ReversalSettingsResource = "ReferralReversalSettings";

    public const string CodeRegenerated = "referrals.code_regenerated";
    public const string CodeRevoked = "referrals.code_revoked";
    public const string FraudReviewResolved = "referrals.fraud_review_resolved";
    public const string ProgramCreated = "referrals.program_created";
    public const string ProgramPolicyUpdated = "referrals.program_policy_updated";
    public const string ProgramActivated = "referrals.program_activated";
    public const string ProgramSuspended = "referrals.program_suspended";
    public const string RewardCaseReviewed = "referrals.reward_case_reviewed";
    public const string ReversalSettingsUpdated = "referrals.reversal_settings_updated";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        Guid? targetTenantId = null,
        object? after = null,
        string? reason = null,
        bool sensitiveRead = false
    ) =>
        PlatformOperatorAudit.BuildFor(
            stamp,
            SourceService,
            new PlatformOperatorAction(action, resourceType, resourceId)
            {
                TargetTenantId = targetTenantId,
                After = after,
                Reason = ReasonOf(reason),
                IsSensitiveRead = sensitiveRead,
            }
        );

    /// <summary>
    /// Motivo del operador (10–500). Se exige si la orden viene de la consola: trae sello o trae motivo (el
    /// controlador de plataforma siempre lo manda). Sin ninguno de los dos es un flujo interno y no aplica.
    /// </summary>
    public static Result RequireReason(PlatformOperatorStamp? stamp, string? reason) =>
        stamp is null && reason is null ? Result.Success()
        : PlatformReason.Create(reason).IsSuccess ? Result.Success()
        : Result.Failure(PlatformReason.Invalid);

    /// <summary>Solo viaja el motivo que cumple <see cref="PlatformReason"/>; el completo queda en la auditoría de Referrals.</summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    /// <summary>Cambio sobre un programa: su estado y la versión de su política.</summary>
    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> ForProgram(
        PlatformOperatorStamp? stamp,
        string action,
        ReferralProgram program,
        string? reason = null
    ) =>
        Build(
            stamp,
            action,
            ReferralProgramResource,
            program.Id.ToString(),
            program.TenantScopeId,
            new { Status = program.Status.ToString(), program.PolicyVersion },
            reason
        );
}

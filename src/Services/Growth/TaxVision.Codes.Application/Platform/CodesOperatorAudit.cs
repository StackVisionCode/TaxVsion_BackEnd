using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Codes.Domain.Definitions;

namespace TaxVision.Codes.Application.Platform;

/// <summary>
/// V2-F2-L06: acciones de operador sobre códigos y giftcards que Growth registra en la auditoría de plataforma. Solo
/// con el sello del comando. Application no conoce el bus: el handler devuelve el registro junto al resultado y
/// Wolverine lo publica por el outbox del mismo mensaje. Una repetición idempotente no corre el cuerpo y no lo repite.
/// </summary>
public static class CodesOperatorAudit
{
    public const string SourceService = "Growth";
    public const string CodeDefinitionResource = "CodeDefinition";
    public const string CodeReservationResource = "CodeReservation";

    public const string DefinitionCreated = "codes.definition_created";
    public const string GiftcardSent = "codes.giftcard_sent";
    public const string Activated = "codes.activated";
    public const string Revoked = "codes.revoked";
    public const string Suspended = "codes.suspended";
    public const string Reactivated = "codes.reactivated";
    public const string RulePublished = "codes.rule_published";
    public const string ScopesUpdated = "codes.scopes_updated";
    public const string DiscountCapUpdated = "codes.discount_cap_updated";
    public const string LateReservationForceCommitted = "codes.late_reservation_force_committed";
    public const string RedemptionsViewed = "codes.redemptions_viewed";

    // Nunca llevan el código en claro.
    public const string TokenRevealed = "codes.token_revealed";
    public const string TokenRotated = "codes.token_rotated";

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

    /// <summary>Solo viaja el motivo que cumple <see cref="PlatformReason"/>; el completo queda en la auditoría de Codes.</summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    /// <summary>Cambio sobre una definición: por defecto lleva solo su estado.</summary>
    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> ForDefinition(
        PlatformOperatorStamp? stamp,
        string action,
        CodeDefinition definition,
        object? after = null,
        string? reason = null
    ) =>
        Build(
            stamp,
            action,
            CodeDefinitionResource,
            definition.Id.ToString(),
            TargetTenantOf(definition.TenantId, definition.TenantScopeId),
            after ?? new { Status = definition.Status.ToString() },
            reason
        );

    /// <summary>La oficina afectada: la dueña si no es la plataforma; si no, aquella a la que se acota el código.</summary>
    public static Guid? TargetTenantOf(Guid ownerTenantId, Guid? tenantScopeId) =>
        ownerTenantId != PlatformTenant.Id ? ownerTenantId : tenantScopeId;
}

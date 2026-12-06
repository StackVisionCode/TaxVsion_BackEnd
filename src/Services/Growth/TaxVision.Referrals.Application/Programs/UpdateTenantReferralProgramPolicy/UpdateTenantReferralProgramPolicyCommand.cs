using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Referrals.Application.Programs.CreateTenantReferralProgram;

namespace TaxVision.Referrals.Application.Programs.UpdateTenantReferralProgramPolicy;

/// <summary>Cambia la política del programa (nueva versión). Los campos omitidos conservan su valor actual.</summary>
public sealed record UpdateTenantReferralProgramPolicyCommand(
    Guid ProgramId,
    TenantReferralProgramPolicyInput Policy,
    Guid ActorUserId,
    string IdempotencyKey,
    // Motivo del operador (10–500); null solo fuera de la consola.
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);

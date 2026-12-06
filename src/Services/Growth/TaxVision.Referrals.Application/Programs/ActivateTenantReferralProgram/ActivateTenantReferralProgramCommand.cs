using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Referrals.Application.Programs.ActivateTenantReferralProgram;

public sealed record ActivateTenantReferralProgramCommand(
    Guid ProgramId,
    Guid ActorUserId,
    string IdempotencyKey,
    // Motivo del operador (10–500); null solo fuera de la consola.
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);

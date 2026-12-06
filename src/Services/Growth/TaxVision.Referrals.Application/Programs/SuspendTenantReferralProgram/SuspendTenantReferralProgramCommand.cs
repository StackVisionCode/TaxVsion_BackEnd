using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Referrals.Application.Programs.SuspendTenantReferralProgram;

public sealed record SuspendTenantReferralProgramCommand(
    Guid ProgramId,
    Guid ActorUserId,
    string IdempotencyKey,
    // Motivo del operador (10–500); null solo fuera de la consola.
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);

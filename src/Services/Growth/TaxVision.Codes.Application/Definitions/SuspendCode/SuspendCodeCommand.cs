using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Codes.Application.Definitions.SuspendCode;

public sealed record SuspendCodeCommand(
    Guid OwnerTenantId,
    Guid CodeDefinitionId,
    Guid ActorUserId,
    string IdempotencyKey,
    // Motivo del operador (10–500); null solo fuera de la consola.
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);

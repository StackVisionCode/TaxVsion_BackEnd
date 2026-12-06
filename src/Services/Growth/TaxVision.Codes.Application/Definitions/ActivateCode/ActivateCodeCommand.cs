using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Codes.Application.Definitions.ActivateCode;

public sealed record ActivateCodeCommand(
    Guid OwnerTenantId,
    Guid CodeDefinitionId,
    Guid ActorUserId,
    string IdempotencyKey,
    // Motivo del operador (10–500); null solo fuera de la consola.
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);

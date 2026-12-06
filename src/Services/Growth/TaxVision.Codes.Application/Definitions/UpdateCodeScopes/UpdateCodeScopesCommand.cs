using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Codes.Application.Definitions.CreateCodeDefinition;

namespace TaxVision.Codes.Application.Definitions.UpdateCodeScopes;

/// <summary>Reemplaza la lista completa de alcances; vale para las próximas cotizaciones.</summary>
public sealed record UpdateCodeScopesCommand(
    Guid OwnerTenantId,
    Guid CodeDefinitionId,
    IReadOnlyCollection<CreateCodeScopeInput> Scopes,
    Guid ActorUserId,
    string IdempotencyKey,
    // Motivo del operador (10–500); null solo fuera de la consola.
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);

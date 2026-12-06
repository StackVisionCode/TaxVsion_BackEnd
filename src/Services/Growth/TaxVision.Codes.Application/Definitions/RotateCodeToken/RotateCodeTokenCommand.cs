using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Codes.Application.Definitions.RotateCodeToken;

/// <summary>Cambia el código de una promoción de plataforma. Sin <c>NewCode</c> se genera uno.</summary>
public sealed record RotateCodeTokenCommand(
    Guid CodeDefinitionId,
    string? NewCode,
    Guid ActorUserId,
    string IdempotencyKey,
    // Motivo del operador (10–500); null solo fuera de la consola.
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
)
{
    public override string ToString() =>
        $"{nameof(RotateCodeTokenCommand)} {{ CodeDefinitionId = {CodeDefinitionId}, NewCode = <redacted> }}";
}

public sealed record RotateCodeTokenResponse(string Code, string Display)
{
    public override string ToString() =>
        $"{nameof(RotateCodeTokenResponse)} {{ Code = <redacted>, Display = {Display} }}";
}

/// <summary>Lo que guarda la idempotencia: el código va cifrado, nunca en claro.</summary>
public sealed record RotatedCodeToken(Guid CodeDefinitionId, string ProtectedCode, string Display);

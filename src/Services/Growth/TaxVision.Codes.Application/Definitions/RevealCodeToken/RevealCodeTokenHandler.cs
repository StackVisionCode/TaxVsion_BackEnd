using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Codes.Application.Abstractions;
using TaxVision.Codes.Application.Platform;
using TaxVision.Codes.Domain.Definitions;

namespace TaxVision.Codes.Application.Definitions.RevealCodeToken;

/// <summary>Ver el código guardado de una promoción o giftcard de plataforma. Motivo opcional.</summary>
public sealed record RevealCodeTokenQuery(
    Guid CodeDefinitionId,
    Guid ActorUserId,
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);

public sealed record RevealCodeTokenResponse(string Code)
{
    public override string ToString() => $"{nameof(RevealCodeTokenResponse)} {{ Code = <redacted> }}";
}

public static class RevealCodeTokenHandler
{
    /// <summary>Lectura sensible: con sello devuelve su registro de auditoría, sin el código.</summary>
    public static async Task<(
        Result<RevealCodeTokenResponse> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        RevealCodeTokenQuery query,
        ICodeDefinitionRepository definitions,
        ICodeTokenVault vault,
        CancellationToken ct
    )
    {
        var result = await RevealAsync(query, definitions, vault, ct);
        if (result.IsFailure)
            return (result, null);

        var audit = CodesOperatorAudit.Build(
            query.Operator,
            CodesOperatorAudit.TokenRevealed,
            CodesOperatorAudit.CodeDefinitionResource,
            query.CodeDefinitionId.ToString(),
            reason: query.Reason,
            sensitiveRead: true
        );
        return audit.IsFailure ? (Result.Failure<RevealCodeTokenResponse>(audit.Error), null) : (result, audit.Value);
    }

    private static async Task<Result<RevealCodeTokenResponse>> RevealAsync(
        RevealCodeTokenQuery query,
        ICodeDefinitionRepository definitions,
        ICodeTokenVault vault,
        CancellationToken ct
    )
    {
        if (query.CodeDefinitionId == Guid.Empty || query.ActorUserId == Guid.Empty)
            return Fail("Codes.RevealToken.InvalidRequest", "The code and the actor are required.");

        var definition = await definitions.GetOwnedByIdAsync(PlatformTenant.Id, query.CodeDefinitionId, ct);
        if (definition is null || definition.OwnerScope != CodeOwnerScope.Platform)
            return Fail("Codes.RevealToken.NotFound", "The code does not exist.");

        if (definition.ProtectedToken is null)
            return Fail("Codes.RevealToken.NotStored", "This code was not stored. Rotate it to get a new one.");

        var code = vault.Reveal(definition.ProtectedToken);
        return code.IsSuccess
            ? Result.Success(new RevealCodeTokenResponse(code.Value))
            : Fail("Codes.RevealToken.Unreadable", "The stored code cannot be read. Rotate it to get a new one.");
    }

    private static Result<RevealCodeTokenResponse> Fail(string code, string message) =>
        Result.Failure<RevealCodeTokenResponse>(new Error(code, message));
}

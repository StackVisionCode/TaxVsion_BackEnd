using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Codes.Application.Abstractions;
using TaxVision.Codes.Application.Common;
using TaxVision.Codes.Application.Platform;
using TaxVision.Codes.Domain.Definitions;
using TaxVision.Codes.Domain.ValueObjects;

namespace TaxVision.Codes.Application.Definitions.RotateCodeToken;

/// <summary>
/// Cambia el código de una promoción de plataforma (códigos de antes sin guardar, o uno filtrado). El anterior deja de
/// servir. La idempotencia guarda el código cifrado; una repetición devuelve el mismo código sin rotar otra vez.
/// </summary>
public static class RotateCodeTokenHandler
{
    public static async Task<(
        Result<RotateCodeTokenResponse> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        RotateCodeTokenCommand command,
        ICodeDefinitionRepository definitions,
        ICodeTokenHasher hasher,
        ICodeTokenVault vault,
        IBusinessIdempotencyExecutor idempotency,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        PlatformOperatorActionRecordedIntegrationEvent? operatorAudit = null;
        var rotated = await RotateAsync(
            command,
            definitions,
            hasher,
            vault,
            idempotency,
            timeProvider,
            a => operatorAudit = a,
            ct
        );
        if (rotated.IsFailure)
            return (Result.Failure<RotateCodeTokenResponse>(rotated.Error), null);

        var code = vault.Reveal(rotated.Value.ProtectedCode);
        return code.IsFailure
            ? (Fail("Codes.RotateToken.Unreadable", "The new code cannot be read."), null)
            : (Result.Success(new RotateCodeTokenResponse(code.Value, rotated.Value.Display)), operatorAudit);
    }

    private static async Task<Result<RotatedCodeToken>> RotateAsync(
        RotateCodeTokenCommand command,
        ICodeDefinitionRepository definitions,
        ICodeTokenHasher hasher,
        ICodeTokenVault vault,
        IBusinessIdempotencyExecutor idempotency,
        TimeProvider timeProvider,
        Action<PlatformOperatorActionRecordedIntegrationEvent?> onAudit,
        CancellationToken ct
    )
    {
        if (command.CodeDefinitionId == Guid.Empty || command.ActorUserId == Guid.Empty)
            return Failure("Codes.RotateToken.InvalidRequest", "The code and the actor are required.");

        var reason = CodesOperatorAudit.RequireReason(command.Operator, command.Reason);
        if (reason.IsFailure)
            return Result.Failure<RotatedCodeToken>(reason.Error);

        var keyResult = IdempotencyKey.Create(command.IdempotencyKey);
        if (keyResult.IsFailure)
            return Result.Failure<RotatedCodeToken>(keyResult.Error);

        var typed = string.IsNullOrWhiteSpace(command.NewCode) ? null : command.NewCode.Trim().ToUpperInvariant();
        var typedHash = typed is null ? null : hasher.Hash(typed);
        if (typedHash is { IsFailure: true })
            return Result.Failure<RotatedCodeToken>(typedHash.Error);

        // La huella lleva el hash del código pedido, nunca el código.
        var fingerprint = OperationFingerprint.Create(
            PlatformTenant.Id,
            command.CodeDefinitionId,
            command.ActorUserId,
            typedHash?.Value.Value ?? "generated"
        );
        return await idempotency.ExecuteAsync(
            PlatformTenant.Id,
            "Codes.RotateCodeToken.v1",
            command.CodeDefinitionId,
            keyResult.Value,
            fingerprint,
            operationCt => ApplyAsync(command, typed, definitions, hasher, vault, timeProvider, onAudit, operationCt),
            ct
        );
    }

    private static async Task<Result<RotatedCodeToken>> ApplyAsync(
        RotateCodeTokenCommand command,
        string? typed,
        ICodeDefinitionRepository definitions,
        ICodeTokenHasher hasher,
        ICodeTokenVault vault,
        TimeProvider timeProvider,
        Action<PlatformOperatorActionRecordedIntegrationEvent?> onAudit,
        CancellationToken ct
    )
    {
        var definition = await definitions.GetOwnedByIdAsync(PlatformTenant.Id, command.CodeDefinitionId, ct);
        if (definition is null || definition.OwnerScope != CodeOwnerScope.Platform)
            return Failure("Codes.RotateToken.NotFound", "The code does not exist.");

        var token = typed ?? CodeTokenGenerator.Generate(definition.Display.Prefix);
        var hash = hasher.Hash(token);
        if (hash.IsFailure)
            return Result.Failure<RotatedCodeToken>(hash.Error);

        var display = CodeDisplay.FromToken(token);
        if (display.IsFailure)
            return Result.Failure<RotatedCodeToken>(display.Error);

        var protectedCode = vault.Protect(token);
        var rotated = definition.RotateToken(
            hash.Value,
            display.Value,
            protectedCode,
            command.ActorUserId,
            timeProvider.GetUtcNow().UtcDateTime
        );
        if (rotated.IsFailure)
            return Result.Failure<RotatedCodeToken>(rotated.Error);

        var audit = CodesOperatorAudit.ForDefinition(
            command.Operator,
            CodesOperatorAudit.TokenRotated,
            definition,
            new { Status = definition.Status.ToString(), Generated = typed is null },
            command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure<RotatedCodeToken>(audit.Error);

        onAudit(audit.Value);
        return Result.Success(new RotatedCodeToken(definition.Id, protectedCode, display.Value.ToString()));
    }

    private static Result<RotatedCodeToken> Failure(string code, string message) =>
        Result.Failure<RotatedCodeToken>(new Error(code, message));

    private static Result<RotateCodeTokenResponse> Fail(string code, string message) =>
        Result.Failure<RotateCodeTokenResponse>(new Error(code, message));
}

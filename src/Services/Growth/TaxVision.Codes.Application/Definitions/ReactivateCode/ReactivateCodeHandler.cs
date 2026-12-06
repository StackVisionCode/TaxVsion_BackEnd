using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Codes.Application.Abstractions;
using TaxVision.Codes.Application.Common;
using TaxVision.Codes.Application.Definitions.Common;
using TaxVision.Codes.Application.Platform;
using TaxVision.Codes.Domain.ValueObjects;

namespace TaxVision.Codes.Application.Definitions.ReactivateCode;

public static class ReactivateCodeHandler
{
    /// <summary>Con sello de operador devuelve además el registro de auditoría; Wolverine lo publica en cascada.</summary>
    public static async Task<(
        Result<CodeDefinitionStateResponse> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        ReactivateCodeCommand command,
        ICodeDefinitionRepository definitions,
        IBusinessIdempotencyExecutor idempotency,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        PlatformOperatorActionRecordedIntegrationEvent? operatorAudit = null;
        var result = await ReactivateAsync(command, definitions, idempotency, timeProvider, a => operatorAudit = a, ct);
        return (result, result.IsSuccess ? operatorAudit : null);
    }

    private static async Task<Result<CodeDefinitionStateResponse>> ReactivateAsync(
        ReactivateCodeCommand command,
        ICodeDefinitionRepository definitions,
        IBusinessIdempotencyExecutor idempotency,
        TimeProvider timeProvider,
        Action<PlatformOperatorActionRecordedIntegrationEvent?> onAudit,
        CancellationToken ct
    )
    {
        var validationResult = Validate(command);
        if (validationResult.IsFailure)
            return Result.Failure<CodeDefinitionStateResponse>(validationResult.Error);

        var keyResult = IdempotencyKey.Create(command.IdempotencyKey);
        if (keyResult.IsFailure)
            return Result.Failure<CodeDefinitionStateResponse>(keyResult.Error);

        var fingerprint = OperationFingerprint.Create(
            command.OwnerTenantId,
            command.CodeDefinitionId,
            command.ActorUserId
        );
        return await idempotency.ExecuteAsync(
            command.OwnerTenantId,
            "Codes.ReactivateCode.v1",
            command.CodeDefinitionId,
            keyResult.Value,
            fingerprint,
            async operationCt =>
            {
                var definition = await definitions.GetOwnedByIdAsync(
                    command.OwnerTenantId,
                    command.CodeDefinitionId,
                    operationCt
                );
                if (definition is null || definition.TenantId != command.OwnerTenantId)
                    return Failure("Codes.ReactivateCode.NotFound", "Owned code definition was not found.");

                var reactivateResult = definition.Reactivate(command.ActorUserId, timeProvider.GetUtcNow().UtcDateTime);
                if (reactivateResult.IsFailure)
                    return Result.Failure<CodeDefinitionStateResponse>(reactivateResult.Error);

                var audit = CodesOperatorAudit.ForDefinition(
                    command.Operator,
                    CodesOperatorAudit.Reactivated,
                    definition,
                    reason: command.Reason
                );
                if (audit.IsFailure)
                    return Result.Failure<CodeDefinitionStateResponse>(audit.Error);

                onAudit(audit.Value);
                return Result.Success(CodeDefinitionStateResponse.From(definition));
            },
            ct
        );
    }

    private static Result Validate(ReactivateCodeCommand command)
    {
        if (command.OwnerTenantId == Guid.Empty)
            return Result.Failure(new Error("Codes.ReactivateCode.InvalidOwner", "OwnerTenantId is required."));

        if (command.CodeDefinitionId == Guid.Empty)
            return Result.Failure(new Error("Codes.ReactivateCode.InvalidDefinition", "CodeDefinitionId is required."));

        if (command.ActorUserId == Guid.Empty)
            return Result.Failure(new Error("Codes.ReactivateCode.InvalidActor", "ActorUserId is required."));

        return CodesOperatorAudit.RequireReason(command.Operator, command.Reason);
    }

    private static Result<CodeDefinitionStateResponse> Failure(string code, string message) =>
        Result.Failure<CodeDefinitionStateResponse>(new Error(code, message));
}

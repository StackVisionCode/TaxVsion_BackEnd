using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Codes.Application.Abstractions;
using TaxVision.Codes.Application.Common;
using TaxVision.Codes.Application.Definitions.Common;
using TaxVision.Codes.Application.Platform;
using TaxVision.Codes.Domain.Definitions;
using TaxVision.Codes.Domain.ValueObjects;

namespace TaxVision.Codes.Application.Definitions.CreateCodeDefinition;

public static class CreateCodeDefinitionHandler
{
    private const string Prefix = "Codes.CreateCodeDefinition";

    /// <summary>Con sello de operador devuelve además el registro de auditoría; Wolverine lo publica en cascada.</summary>
    public static async Task<(
        Result<CreateCodeDefinitionResponse> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        CreateCodeDefinitionCommand command,
        ICodeDefinitionRepository definitions,
        ICodeTokenHasher tokenHasher,
        ICodeTokenVault vault,
        IBusinessIdempotencyExecutor idempotency,
        TimeProvider timeProvider,
        ICodeDiscountCapSettingsRepository discountCaps,
        CancellationToken ct
    )
    {
        PlatformOperatorActionRecordedIntegrationEvent? operatorAudit = null;
        var result = await CreateAsync(
            command,
            definitions,
            tokenHasher,
            vault,
            idempotency,
            timeProvider,
            discountCaps,
            a => operatorAudit = a,
            ct
        );
        return (result, result.IsSuccess ? operatorAudit : null);
    }

    private static async Task<Result<CreateCodeDefinitionResponse>> CreateAsync(
        CreateCodeDefinitionCommand command,
        ICodeDefinitionRepository definitions,
        ICodeTokenHasher tokenHasher,
        ICodeTokenVault vault,
        IBusinessIdempotencyExecutor idempotency,
        TimeProvider timeProvider,
        ICodeDiscountCapSettingsRepository discountCaps,
        Action<PlatformOperatorActionRecordedIntegrationEvent?> onAudit,
        CancellationToken ct
    )
    {
        if (command.OwnerTenantId == Guid.Empty)
            return Failure("Codes.CreateCodeDefinition.InvalidOwner", "OwnerTenantId is required.");

        if (command.ActorUserId == Guid.Empty)
            return Failure("Codes.CreateCodeDefinition.InvalidActor", "ActorUserId is required.");

        var reason = CodesOperatorAudit.RequireReason(command.Operator, command.Reason);
        if (reason.IsFailure)
            return Result.Failure<CreateCodeDefinitionResponse>(reason.Error);

        if (string.IsNullOrWhiteSpace(command.CodeToken))
            return Failure("Codes.CreateCodeDefinition.InvalidToken", "Code token is required.");

        var keyResult = IdempotencyKey.Create(command.IdempotencyKey);
        if (keyResult.IsFailure)
            return Result.Failure<CreateCodeDefinitionResponse>(keyResult.Error);

        var hashResult = tokenHasher.Hash(command.CodeToken);
        if (hashResult.IsFailure)
            return Result.Failure<CreateCodeDefinitionResponse>(hashResult.Error);

        var displayResult = CodeDisplay.FromToken(command.CodeToken);
        if (displayResult.IsFailure)
            return Result.Failure<CreateCodeDefinitionResponse>(displayResult.Error);

        var benefitResult = CodeRuleInputs.Benefit(
            Prefix,
            command.BenefitType,
            command.PercentageBasisPoints,
            command.FixedAmountCents,
            command.FixedAmountCurrency
        );
        if (benefitResult.IsFailure)
            return Result.Failure<CreateCodeDefinitionResponse>(benefitResult.Error);

        var minimumPurchaseResult = CodeRuleInputs.MinimumPurchase(
            Prefix,
            command.MinimumPurchaseAmountCents,
            command.MinimumPurchaseCurrency
        );
        if (minimumPurchaseResult.IsFailure)
            return Result.Failure<CreateCodeDefinitionResponse>(minimumPurchaseResult.Error);

        var durationResult = CodeDuration.Create(command.Duration, command.DurationMonths);
        if (durationResult.IsFailure)
            return Result.Failure<CreateCodeDefinitionResponse>(durationResult.Error);

        var scopes = ScopesWithRestriction(command);

        var expiresAtUtc = command.ExpiresOn is { } day ? CommercialTimeZone.EndOfDayUtc(day) : command.ExpiresAtUtc;
        var canonicalScopes = string.Join(
            ",",
            scopes
                .Select(scope => $"{(int)scope.Type}:{(scope.ScopeId ?? string.Empty).Trim()}:{(int)scope.Mode}")
                .Order(StringComparer.Ordinal)
        );
        var fingerprint = OperationFingerprint.Create(
            command.OwnerTenantId,
            command.OwnerScope,
            command.TenantScopeId,
            command.Name?.Trim(),
            command.Kind,
            hashResult.Value.Value,
            command.BenefitType,
            command.PercentageBasisPoints,
            command.FixedAmountCents,
            command.FixedAmountCurrency?.Trim().ToUpperInvariant(),
            command.MinimumPurchaseAmountCents,
            command.MinimumPurchaseCurrency?.Trim().ToUpperInvariant(),
            command.AllowStacking,
            command.StartsAtUtc,
            expiresAtUtc,
            command.MaxRedemptions,
            command.MaxRedemptionsPerTenant,
            command.MaxRedemptionsPerSubject,
            canonicalScopes,
            command.ActorUserId,
            command.Duration,
            command.DurationMonths,
            command.UsableOn
        );

        return await idempotency.ExecuteAsync(
            command.OwnerTenantId,
            "Codes.CreateCodeDefinition.v1",
            command.OwnerTenantId,
            keyResult.Value,
            fingerprint,
            async operationCt =>
            {
                var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
                var definitionResult = CodeDefinition.Create(
                    command.OwnerTenantId,
                    command.OwnerScope,
                    command.TenantScopeId,
                    command.Name ?? string.Empty,
                    command.Kind,
                    hashResult.Value,
                    displayResult.Value,
                    command.StartsAtUtc,
                    expiresAtUtc,
                    command.MaxRedemptions,
                    command.MaxRedemptionsPerTenant,
                    command.MaxRedemptionsPerSubject,
                    command.ActorUserId,
                    nowUtc,
                    command.UsableOn,
                    vault.Protect(command.CodeToken)
                );
                if (definitionResult.IsFailure)
                    return Result.Failure<CreateCodeDefinitionResponse>(definitionResult.Error);

                var definition = definitionResult.Value;
                var ruleResult = definition.PublishRuleVersion(
                    benefitResult.Value,
                    minimumPurchaseResult.Value,
                    command.AllowStacking,
                    command.ActorUserId,
                    nowUtc,
                    durationResult.Value,
                    await discountCaps.GetAsync(operationCt),
                    command.FinanceApproved
                );
                if (ruleResult.IsFailure)
                    return Result.Failure<CreateCodeDefinitionResponse>(ruleResult.Error);

                foreach (var scope in scopes)
                {
                    var scopeResult = definition.AddScope(
                        scope.Type,
                        scope.ScopeId ?? string.Empty,
                        scope.Mode,
                        command.ActorUserId,
                        nowUtc
                    );
                    if (scopeResult.IsFailure)
                        return Result.Failure<CreateCodeDefinitionResponse>(scopeResult.Error);
                }

                var audit = CodesOperatorAudit.ForDefinition(
                    command.Operator,
                    CodesOperatorAudit.DefinitionCreated,
                    definition,
                    new
                    {
                        Kind = definition.Kind.ToString(),
                        Status = definition.Status.ToString(),
                        BenefitType = command.BenefitType.ToString(),
                    },
                    command.Reason
                );
                if (audit.IsFailure)
                    return Result.Failure<CreateCodeDefinitionResponse>(audit.Error);

                await definitions.AddAsync(definition, operationCt);
                onAudit(audit.Value);
                return Result.Success(CreateCodeDefinitionResponse.From(definition));
            },
            ct
        );
    }

    // RestrictToTenantId es un atajo para un alcance Include de esa oficina.
    private static List<CreateCodeScopeInput> ScopesWithRestriction(CreateCodeDefinitionCommand command)
    {
        var scopes = (command.Scopes ?? []).ToList();
        if (command.RestrictToTenantId is { } tenant)
            scopes.Add(new CreateCodeScopeInput(CodeScopeType.Tenant, tenant.ToString(), CodeScopeMode.Include));
        return scopes;
    }

    private static Result<CreateCodeDefinitionResponse> Failure(string code, string message) =>
        Result.Failure<CreateCodeDefinitionResponse>(new Error(code, message));
}

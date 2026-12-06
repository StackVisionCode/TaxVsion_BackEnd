using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Referrals.Application.Abstractions;
using TaxVision.Referrals.Application.Common;
using TaxVision.Referrals.Application.Platform;
using TaxVision.Referrals.Application.Programs.Common;
using TaxVision.Referrals.Domain.Programs;
using TaxVision.Referrals.Domain.Rewards;

namespace TaxVision.Referrals.Application.Programs.CreateTenantReferralProgram;

public static class CreateTenantReferralProgramHandler
{
    private const string Operation = "Referrals.CreateTenantReferralProgram.v1";

    /// <summary>Con sello de operador devuelve además el registro de auditoría; Wolverine lo publica en cascada.</summary>
    public static async Task<(
        Result<TenantReferralProgramResult> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        CreateTenantReferralProgramCommand command,
        IReferralProgramRepository programs,
        IReferralIdempotencyExecutor idempotency,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        PlatformOperatorActionRecordedIntegrationEvent? operatorAudit = null;
        var result = await CreateAsync(command, programs, idempotency, timeProvider, a => operatorAudit = a, ct);
        return (result, result.IsSuccess ? operatorAudit : null);
    }

    private static async Task<Result<TenantReferralProgramResult>> CreateAsync(
        CreateTenantReferralProgramCommand command,
        IReferralProgramRepository programs,
        IReferralIdempotencyExecutor idempotency,
        TimeProvider timeProvider,
        Action<PlatformOperatorActionRecordedIntegrationEvent?> onAudit,
        CancellationToken ct
    )
    {
        var actor = ApplicationGuards.EnsureActor(command.ActorUserId);
        if (actor.IsFailure)
            return Result.Failure<TenantReferralProgramResult>(actor.Error);

        var reason = ReferralsOperatorAudit.RequireReason(command.Operator, command.Reason);
        if (reason.IsFailure)
            return Result.Failure<TenantReferralProgramResult>(reason.Error);

        if (!IsUtc(command.StartsAtUtc) || (command.EndsAtUtc is { } end && !IsUtc(end)))
        {
            return Failure("ReferralProgram.InvalidUtcPeriod", "StartsAtUtc and EndsAtUtc must use DateTimeKind.Utc.");
        }

        var policy = ResolvePolicy(command.Policy);
        if (policy.IsFailure)
            return Result.Failure<TenantReferralProgramResult>(policy.Error);

        var fingerprint = CanonicalPayloadFingerprint.Compute(
            command.ProgramCode?.Trim().ToUpperInvariant(),
            command.Name?.Trim(),
            command.StartsAtUtc,
            command.EndsAtUtc,
            policy.Value.AttributionWindowDays,
            policy.Value.PaymentSource,
            policy.Value.QualifyingEvent,
            policy.Value.MinimumPaymentAmountCents,
            policy.Value.MinimumPaymentCurrency,
            policy.Value.WaitingPeriodDays,
            policy.Value.MaximumRewardsPerReferrerPerCalendarYear,
            policy.Value.RewardType,
            policy.Value.RewardDefinitionKey,
            policy.Value.RewardBasisPoints,
            policy.Value.RewardCapCents,
            policy.Value.RewardCurrency,
            command.ActorUserId
        );

        return await idempotency.ExecuteAsync(
            PlatformTenant.Id,
            Operation,
            PlatformTenant.Id,
            command.IdempotencyKey,
            fingerprint,
            async operationCt =>
            {
                var created = ReferralProgram.Create(
                    command.ProgramCode ?? string.Empty,
                    command.Name ?? string.Empty,
                    ReferralProgramScope.Platform,
                    tenantScopeId: null,
                    ReferralFlowType.TenantToTenant,
                    policy.Value,
                    command.StartsAtUtc,
                    command.EndsAtUtc,
                    command.IdempotencyKey,
                    fingerprint,
                    command.ActorUserId,
                    timeProvider.GetUtcNow().UtcDateTime
                );
                if (created.IsFailure)
                    return Result.Failure<TenantReferralProgramResult>(created.Error);

                var audit = ReferralsOperatorAudit.ForProgram(
                    command.Operator,
                    ReferralsOperatorAudit.ProgramCreated,
                    created.Value,
                    command.Reason
                );
                if (audit.IsFailure)
                    return Result.Failure<TenantReferralProgramResult>(audit.Error);

                await programs.AddAsync(created.Value, operationCt);
                onAudit(audit.Value);
                return Result.Success(TenantReferralProgramResult.From(created.Value));
            },
            ct
        );
    }

    private static Result<ReferralProgramPolicy> ResolvePolicy(TenantReferralProgramPolicyInput? input) =>
        ReferralProgramPolicyResolver.Resolve(input, ReferralProgramPolicy.TenantToTenantDefaults());

    private static bool IsUtc(DateTime value) => value.Kind == DateTimeKind.Utc;

    private static Result<TenantReferralProgramResult> Failure(string code, string message) =>
        Result.Failure<TenantReferralProgramResult>(new Error(code, message));
}

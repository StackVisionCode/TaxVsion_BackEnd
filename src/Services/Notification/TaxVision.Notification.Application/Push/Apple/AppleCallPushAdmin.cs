using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Platform;
using TaxVision.Notification.Domain.Pushing;

namespace TaxVision.Notification.Application.Push.Apple;

/// <summary>Lo que ve la consola: nunca la clave.</summary>
public sealed record AppleCallPushResponse(
    bool Configured,
    bool Enabled,
    string? KeyId,
    string TeamId,
    string BundleId,
    bool UseSandbox,
    DateTime? UpdatedAtUtc,
    Guid? UpdatedByUserId
)
{
    internal static AppleCallPushResponse From(AppleCallPushAccount? account, AppleCallPushDefaults defaults) =>
        account is null
            ? new(false, false, null, defaults.TeamId, defaults.BundleId, false, null, null)
            : new(
                true,
                account.Enabled,
                account.KeyId,
                account.TeamId,
                account.BundleId,
                account.UseSandbox,
                account.UpdatedAtUtc,
                account.UpdatedByUserId
            );
}

public sealed record GetAppleCallPushQuery;

public static class GetAppleCallPushHandler
{
    public static async Task<AppleCallPushResponse> Handle(
        GetAppleCallPushQuery query,
        IAppleCallPushAccountRepository accounts,
        IOptions<AppleCallPushDefaults> defaults,
        CancellationToken ct
    ) => AppleCallPushResponse.From(await accounts.GetAsync(ct), defaults.Value);
}

public sealed record ConfigureAppleCallPushCommand(
    AppleCallPushInput Input,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class ConfigureAppleCallPushHandler
{
    public static async Task<Result<AppleCallPushResponse>> Handle(
        ConfigureAppleCallPushCommand command,
        IAppleCallPushAccountRepository accounts,
        ISecretProtector protector,
        IAppleCallPushTester tester,
        IOptions<AppleCallPushDefaults> defaults,
        IUnitOfWork unitOfWork,
        IIntegrationEventPublisher publisher,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Todo se valida y se prueba antes de tocar el agregado: Wolverine guarda el DbContext aunque el handler falle.
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<AppleCallPushResponse>(reason.Error);
        if (command.ActorUserId == Guid.Empty)
            return Result.Failure<AppleCallPushResponse>(AppleCallPushErrors.ActorRequired);

        var existing = await accounts.GetAsync(ct);
        var valid = AppleCallPushAccount.Validate(existing, command.Input);
        if (valid.IsFailure)
            return Result.Failure<AppleCallPushResponse>(valid.Error);

        var verified = await VerifyAsync(existing, valid.Value, protector, tester, ct);
        if (verified.IsFailure)
            return Result.Failure<AppleCallPushResponse>(verified.Error);

        // Datos públicos de Apple y si cambió la clave: nunca la clave.
        var audit = NotificationOperatorAudit.Build(
            command.Operator,
            NotificationOperatorAudit.AppleCallPushConfigured,
            NotificationOperatorAudit.AppleCallPushResource,
            AppleCallPushAccount.SingletonId.ToString(),
            after: new
            {
                enabled = valid.Value.Enabled,
                keyId = valid.Value.KeyId,
                useSandbox = valid.Value.UseSandbox,
                keyReplaced = valid.Value.PrivateKey is not null,
            },
            reason: reason.Value.Value
        );
        if (audit.IsFailure)
            return Result.Failure<AppleCallPushResponse>(audit.Error);

        var versionBefore = existing?.Version ?? 0;
        var account = AppleCallPushAccount.Configure(
            existing,
            valid.Value,
            protector.Protect,
            command.ActorUserId,
            clock.GetUtcNow().UtcDateTime
        );
        if (account.Version != versionBefore)
        {
            if (existing is null)
                await accounts.AddAsync(account, ct);
            await unitOfWork.SaveChangesAsync(ct);
            await NotificationOperatorAudit.PublishAsync(publisher, audit.Value, ct);
        }

        return Result.Success(AppleCallPushResponse.From(account, defaults.Value));
    }

    // Apagar siempre se puede, aunque Apple no conteste.
    private static async Task<Result> VerifyAsync(
        AppleCallPushAccount? existing,
        AppleCallPushInput valid,
        ISecretProtector protector,
        IAppleCallPushTester tester,
        CancellationToken ct
    )
    {
        var turnsOn = valid.Enabled && existing?.Enabled != true;
        if (existing is not null && !turnsOn && !existing.ChangesCredentials(valid))
            return Result.Success();

        var key = valid.PrivateKey;
        if (key is null)
        {
            if (!protector.TryUnprotect(existing!.ProtectedKey, out var saved, out _))
                return Result.Failure(AppleCallPushErrors.KeyUnreadable);
            key = saved;
        }

        var check = await tester.TestAsync(
            new(valid.Enabled, valid.KeyId!, valid.TeamId!, valid.BundleId!, valid.UseSandbox, key),
            ct
        );
        return check.Outcome switch
        {
            AppleCallPushOutcome.Succeeded => Result.Success(),
            AppleCallPushOutcome.Rejected => Result.Failure(AppleCallPushErrors.Rejected(check.RejectedField)),
            _ => Result.Failure(AppleCallPushErrors.Unreachable),
        };
    }
}

public sealed record TestAppleCallPushCommand(PlatformOperatorStamp? Operator = null);

public static class TestAppleCallPushHandler
{
    public static async Task<Result<AppleCallPushCheck>> Handle(
        TestAppleCallPushCommand command,
        IAppleCallPushSettings settings,
        IAppleCallPushTester tester,
        IIntegrationEventPublisher publisher,
        CancellationToken ct
    )
    {
        var current = await settings.CurrentAsync(ct);
        var check = current is null
            ? new AppleCallPushCheck(AppleCallPushOutcome.NotConfigured)
            : await tester.TestAsync(current, ct);
        var audit = NotificationOperatorAudit.Build(
            command.Operator,
            NotificationOperatorAudit.AppleCallPushTested,
            NotificationOperatorAudit.AppleCallPushResource,
            AppleCallPushAccount.SingletonId.ToString(),
            after: new { outcome = check.Outcome.ToString() }
        );
        if (audit.IsFailure)
            return Result.Failure<AppleCallPushCheck>(audit.Error);

        await NotificationOperatorAudit.PublishAsync(publisher, audit.Value, ct);
        return Result.Success(check);
    }
}

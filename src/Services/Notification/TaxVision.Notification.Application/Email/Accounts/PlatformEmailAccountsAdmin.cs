using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Platform;
using TaxVision.Notification.Domain.Emailing.Accounts;

namespace TaxVision.Notification.Application.Email.Accounts;

/// <summary>Lo que ve la consola: nunca un secreto, solo si está guardado y sus últimos 4.</summary>
public sealed record PlatformEmailAccountResponse(
    string Code,
    bool Configured,
    DateTime? UpdatedAtUtc,
    Guid? UpdatedByUserId,
    string? WebhookPath,
    IReadOnlyList<PlatformEmailAccountFieldResponse> Fields
);

public sealed record PlatformEmailAccountFieldResponse(
    string Name,
    bool IsSecret,
    bool Required,
    bool Configured,
    string? Value,
    string? Hint,
    bool Rotates,
    DateTime? PreviousValidUntilUtc,
    string? OnlyForTransport
);

internal static class PlatformEmailAccountMapping
{
    private const string WebhookPath = "/notifications/campaign-email/webhooks/smtp2go";

    public static PlatformEmailAccountResponse ToResponse(
        PlatformEmailAccountDefinition definition,
        PlatformEmailAccount? account,
        DateTime nowUtc
    ) =>
        new(
            definition.Code,
            account is not null,
            account?.UpdatedAtUtc,
            account?.UpdatedByUserId,
            definition.Code == PlatformEmailAccountDefinitions.Smtp2GoWebhook ? WebhookPath : null,
            definition
                .Fields.Select(field =>
                {
                    var stored = account?.Field(field.Name);
                    return new PlatformEmailAccountFieldResponse(
                        field.Name,
                        field.IsSecret,
                        field.Required,
                        stored is not null,
                        field.IsSecret ? null : stored?.Value,
                        field.IsSecret ? stored?.Hint : null,
                        field.Rotates,
                        stored?.PreviousIsValidAt(nowUtc) == true ? stored.PreviousValidUntilUtc : null,
                        field.OnlyForTransport
                    );
                })
                .ToList()
        );
}

public sealed record GetPlatformEmailAccountsQuery;

public static class GetPlatformEmailAccountsHandler
{
    public static async Task<IReadOnlyList<PlatformEmailAccountResponse>> Handle(
        GetPlatformEmailAccountsQuery query,
        IPlatformEmailAccountRepository accounts,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var stored = await accounts.ListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        return PlatformEmailAccountDefinitions
            .All.Select(definition =>
                PlatformEmailAccountMapping.ToResponse(
                    definition,
                    stored.FirstOrDefault(account => account.Code == definition.Code),
                    now
                )
            )
            .ToList();
    }
}

public sealed record ConfigurePlatformEmailAccountCommand(
    string Code,
    IReadOnlyDictionary<string, string?> Values,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class ConfigurePlatformEmailAccountHandler
{
    public static async Task<Result<PlatformEmailAccountResponse>> Handle(
        ConfigurePlatformEmailAccountCommand command,
        IPlatformEmailAccountRepository accounts,
        ISecretProtector protector,
        IPlatformEmailAccountTester tester,
        IUnitOfWork unitOfWork,
        IIntegrationEventPublisher publisher,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Todo se valida y se prueba antes de tocar el agregado: Wolverine guarda el DbContext aunque el handler falle.
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<PlatformEmailAccountResponse>(reason.Error);
        if (command.ActorUserId == Guid.Empty)
            return Result.Failure<PlatformEmailAccountResponse>(PlatformEmailAccountErrors.ActorRequired);

        var existing = await accounts.GetAsync(command.Code, ct);
        var change = PlatformEmailAccount.Validate(existing, command.Code, command.Values);
        if (change.IsFailure)
            return Result.Failure<PlatformEmailAccountResponse>(change.Error);

        var definition = PlatformEmailAccountDefinitions.For(command.Code)!;
        var verified = await VerifyAsync(definition, existing, change.Value, protector, tester, ct);
        if (verified.IsFailure)
            return Result.Failure<PlatformEmailAccountResponse>(verified.Error);

        // Solo nombres de campos: nunca valores.
        var audit = NotificationOperatorAudit.Build(
            command.Operator,
            NotificationOperatorAudit.EmailAccountConfigured,
            NotificationOperatorAudit.EmailAccountResource,
            command.Code,
            after: new { changedFields = change.Value.Keys.Order(StringComparer.Ordinal).ToList() },
            reason: reason.Value.Value
        );
        if (audit.IsFailure)
            return Result.Failure<PlatformEmailAccountResponse>(audit.Error);

        var now = clock.GetUtcNow().UtcDateTime;
        var versionBefore = existing?.Version ?? 0;
        var configured = PlatformEmailAccount.Configure(
            existing,
            command.Code,
            command.Values,
            protector.Protect,
            command.ActorUserId,
            now
        );
        if (configured.IsFailure)
            return Result.Failure<PlatformEmailAccountResponse>(configured.Error);

        var account = configured.Value;
        if (account.Version != versionBefore)
        {
            if (existing is null)
                await accounts.AddAsync(account, ct);
            await unitOfWork.SaveChangesAsync(ct);
            await NotificationOperatorAudit.PublishAsync(publisher, audit.Value, ct);
        }

        return Result.Success(PlatformEmailAccountMapping.ToResponse(definition, account, now));
    }

    // Prueba exactamente lo que quedaría guardado: lo que ya había más lo nuevo.
    private static async Task<Result> VerifyAsync(
        PlatformEmailAccountDefinition definition,
        PlatformEmailAccount? existing,
        IReadOnlyDictionary<string, string> change,
        ISecretProtector protector,
        IPlatformEmailAccountTester tester,
        CancellationToken ct
    )
    {
        if (change.Count == 0)
            return Result.Success();

        var candidate = new Dictionary<string, string>(change, StringComparer.Ordinal);
        foreach (var field in definition.Fields)
        {
            if (candidate.ContainsKey(field.Name) || existing?.Field(field.Name) is not { } stored)
                continue;

            if (!stored.IsSecret)
                candidate[field.Name] = stored.Value;
            else if (protector.TryUnprotect(stored.Value, out var plain, out _))
                candidate[field.Name] = plain;
            else
                return Result.Failure(PlatformEmailAccountErrors.FieldRequired(field.Name)); // cambió la llave: escribirlo de nuevo
        }

        var check = await tester.TestAsync(definition.Code, candidate, ct);
        return check.Outcome switch
        {
            EmailAccountConnectionOutcome.Rejected => Result.Failure(
                PlatformEmailAccountErrors.CredentialsRejected(check.RejectedField)
            ),
            EmailAccountConnectionOutcome.Unreachable => Result.Failure(PlatformEmailAccountErrors.ProviderUnreachable),
            _ => Result.Success(),
        };
    }
}

public sealed record TestPlatformEmailAccountCommand(string Code, PlatformOperatorStamp? Operator = null);

public static class TestPlatformEmailAccountHandler
{
    public static async Task<Result<EmailAccountConnectionCheck>> Handle(
        TestPlatformEmailAccountCommand command,
        IPlatformEmailAccountTester tester,
        IIntegrationEventPublisher publisher,
        CancellationToken ct
    )
    {
        if (PlatformEmailAccountDefinitions.For(command.Code) is null)
            return Result.Failure<EmailAccountConnectionCheck>(PlatformEmailAccountErrors.NotSupported);

        var check = await tester.TestAsync(command.Code, candidate: null, ct);
        var audit = NotificationOperatorAudit.Build(
            command.Operator,
            NotificationOperatorAudit.EmailAccountTested,
            NotificationOperatorAudit.EmailAccountResource,
            command.Code,
            after: new { outcome = check.Outcome.ToString() }
        );
        if (audit.IsFailure)
            return Result.Failure<EmailAccountConnectionCheck>(audit.Error);

        await NotificationOperatorAudit.PublishAsync(publisher, audit.Value, ct);
        return Result.Success(check);
    }
}

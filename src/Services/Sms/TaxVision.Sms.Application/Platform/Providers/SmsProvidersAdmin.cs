using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Sms.Application.Providers;
using TaxVision.Sms.Domain.Providers;
using Wolverine;

namespace TaxVision.Sms.Application.Platform.Providers;

/// <summary>Lo que ve la consola: nunca un secreto, solo si está guardado y sus últimos 4.</summary>
public sealed record SmsProviderAdminResponse(
    string Code,
    bool Configured,
    long CredentialsVersion,
    DateTime? UpdatedAtUtc,
    Guid? UpdatedByUserId,
    string StatusWebhookPath,
    string InboundWebhookPath,
    IReadOnlyList<SmsProviderFieldResponse> Fields
);

public sealed record SmsProviderFieldResponse(
    string Name,
    bool IsSecret,
    bool Required,
    bool Configured,
    string? Value,
    string? Hint,
    bool Rotates,
    DateTime? PreviousValidUntilUtc
);

/// <summary>Order: el que se usa ahora. MaxProviders: principal más respaldos. CodeSending: SharedNumber o
/// SeparateNumber.</summary>
public sealed record SmsProvidersResponse(
    bool EncryptionAvailable,
    IReadOnlyList<string> Order,
    int MaxProviders,
    string CodeSending,
    IReadOnlyList<SmsProviderAdminResponse> Providers
);

public static class SmsProvidersAdminErrors
{
    public static readonly Error EncryptionKeyMissing = new(
        "SmsProvider.EncryptionKeyMissing",
        "Provider credentials can't be stored until the encryption key is configured on the server."
    );

    public static readonly Error ProviderUnreachable = new(
        "SmsProvider.Unreachable",
        "The provider couldn't be reached to check the credentials. Nothing was saved; try again."
    );

    public static Error CredentialsRejected(string? field) =>
        new(
            "SmsProvider.CredentialsRejected",
            field is null
                ? "The provider rejected these credentials. Nothing was saved."
                : $"The provider rejected the value of '{field}'. Nothing was saved."
        );
}

internal static class SmsProvidersAdminMapping
{
    public static SmsProviderAdminResponse ToResponse(
        SmsProviderDefinition definition,
        SmsProviderAccount? account,
        DateTime nowUtc
    ) =>
        new(
            definition.Code,
            account is not null,
            account?.CredentialsVersion ?? 0,
            account?.UpdatedAtUtc,
            account?.UpdatedByUserId,
            $"/sms/webhooks/{definition.Code}/status",
            $"/sms/webhooks/{definition.Code}/inbound",
            definition
                .Fields.Select(field =>
                {
                    var stored = account?.Field(field.Name);
                    return new SmsProviderFieldResponse(
                        field.Name,
                        field.IsSecret,
                        field.Required,
                        stored is not null,
                        field.IsSecret ? null : stored?.Value,
                        field.IsSecret ? stored?.Hint : null,
                        field.Rotates,
                        stored?.PreviousIsValidAt(nowUtc) == true ? stored.PreviousValidUntilUtc : null
                    );
                })
                .ToList()
        );

    public static SmsProvidersResponse ToResponse(
        bool encryptionAvailable,
        IReadOnlyList<string> order,
        SmsCodeSending codeSending,
        IReadOnlyList<SmsProviderAccount> accounts,
        DateTime nowUtc
    ) =>
        new(
            encryptionAvailable,
            order,
            SmsRoutingPolicy.MaxProviders,
            codeSending.ToString(),
            SmsProviderDefinitions
                .All.Select(definition =>
                    ToResponse(definition, accounts.FirstOrDefault(a => a.Code == definition.Code), nowUtc)
                )
                .ToList()
        );
}

public sealed record GetSmsProvidersQuery;

public static class GetSmsProvidersHandler
{
    public static async Task<SmsProvidersResponse> Handle(
        GetSmsProvidersQuery query,
        ISmsProviderAccountRepository accounts,
        ISmsProviderSecretCipher cipher,
        ISmsRoutingInUse routing,
        TimeProvider clock,
        CancellationToken ct
    ) =>
        SmsProvidersAdminMapping.ToResponse(
            cipher.IsAvailable,
            routing.Order,
            routing.CodeSending,
            await accounts.ListAsync(ct),
            clock.GetUtcNow().UtcDateTime
        );
}

public sealed record ConfigureSmsProviderCommand(
    string Code,
    IReadOnlyDictionary<string, string?> Values,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class ConfigureSmsProviderHandler
{
    public static async Task<Result<SmsProviderAdminResponse>> Handle(
        ConfigureSmsProviderCommand command,
        ISmsProviderAccountRepository accounts,
        ISmsProviderSecretCipher cipher,
        ISmsProviderConnectionTester tester,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Todo se valida y se prueba antes de tocar el agregado: Wolverine guarda el DbContext aunque el handler falle.
        if (!cipher.IsAvailable)
            return Result.Failure<SmsProviderAdminResponse>(SmsProvidersAdminErrors.EncryptionKeyMissing);
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<SmsProviderAdminResponse>(reason.Error);
        if (command.ActorUserId == Guid.Empty)
            return Result.Failure<SmsProviderAdminResponse>(SmsProviderErrors.ActorRequired);

        var existing = await accounts.GetAsync(command.Code, ct);
        var values = Normalize(command.Values);
        var change = SmsProviderAccount.Validate(existing, command.Code, values);
        if (change.IsFailure)
            return Result.Failure<SmsProviderAdminResponse>(change.Error);

        var definition = SmsProviderDefinitions.For(command.Code)!;
        var verified = await VerifyAsync(definition, existing, change.Value, cipher, tester, ct);
        if (verified.IsFailure)
            return Result.Failure<SmsProviderAdminResponse>(verified.Error);

        // Solo nombres de campos: nunca valores.
        var audit = SmsOperatorAudit.Build(
            command.Operator,
            SmsOperatorAudit.ProviderConfigured,
            SmsOperatorAudit.ProviderResource,
            command.Code,
            after: new { changedFields = change.Value.Keys.Order(StringComparer.Ordinal).ToList() },
            reason: reason.Value.Value
        );
        if (audit.IsFailure)
            return Result.Failure<SmsProviderAdminResponse>(audit.Error);

        var now = clock.GetUtcNow().UtcDateTime;
        var versionBefore = existing?.CredentialsVersion ?? 0;
        var configured = SmsProviderAccount.Configure(
            existing,
            command.Code,
            values,
            cipher.Protect,
            command.ActorUserId,
            now
        );
        if (configured.IsFailure)
            return Result.Failure<SmsProviderAdminResponse>(configured.Error);

        var account = configured.Value;
        if (account.CredentialsVersion != versionBefore)
        {
            if (existing is null)
                await accounts.AddAsync(account, ct);
            await unitOfWork.SaveChangesAsync(ct);
            await SmsOperatorAudit.PublishAsync(bus, audit.Value);
        }

        return Result.Success(SmsProvidersAdminMapping.ToResponse(definition, account, now));
    }

    // Prueba exactamente lo que quedaría guardado: lo que ya había más lo nuevo.
    private static async Task<Result> VerifyAsync(
        SmsProviderDefinition definition,
        SmsProviderAccount? existing,
        IReadOnlyDictionary<string, string> change,
        ISmsProviderSecretCipher cipher,
        ISmsProviderConnectionTester tester,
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
            else if (cipher.TryUnprotect(stored.Value, out var plain))
                candidate[field.Name] = plain;
            else
                return Result.Failure(SmsProviderErrors.FieldRequired(field.Name)); // cambió la llave: escribirlo de nuevo
        }

        var check = await tester.TestAsync(definition.Code, candidate, ct);
        return check.Outcome switch
        {
            SmsProviderConnectionOutcome.Rejected => Result.Failure(
                SmsProvidersAdminErrors.CredentialsRejected(check.RejectedField)
            ),
            SmsProviderConnectionOutcome.Unreachable => Result.Failure(SmsProvidersAdminErrors.ProviderUnreachable),
            _ => Result.Success(),
        };
    }

    // Las URL se guardan sin barra final.
    private static Dictionary<string, string?> Normalize(IReadOnlyDictionary<string, string?> values) =>
        values.ToDictionary(
            pair => pair.Key,
            pair => pair.Key == SmsProviderFields.BaseUrl ? pair.Value?.Trim().TrimEnd('/') : pair.Value,
            StringComparer.Ordinal
        );
}

public sealed record SetSmsRoutingCommand(
    IReadOnlyList<string> Order,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class SetSmsRoutingHandler
{
    public static async Task<Result<SmsProvidersResponse>> Handle(
        SetSmsRoutingCommand command,
        ISmsProviderAccountRepository accounts,
        ISmsAdapterFactory adapters,
        ISmsProviderSecretCipher cipher,
        ISmsRoutingInUse routing,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        if (!cipher.IsAvailable)
            return Result.Failure<SmsProvidersResponse>(SmsProvidersAdminErrors.EncryptionKeyMissing);
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<SmsProvidersResponse>(reason.Error);
        if (command.ActorUserId == Guid.Empty)
            return Result.Failure<SmsProvidersResponse>(SmsProviderErrors.ActorRequired);

        // El proveedor de prueba (fake) no tiene cuenta: vale solo si el entorno lo registró.
        var stored = await accounts.ListAsync(ct);
        bool CanSend(string code) =>
            adapters.TryResolve(code, out _)
            && (SmsProviderDefinitions.For(code) is null || stored.Any(account => account.Code == code));

        var valid = SmsRoutingPolicy.Validate(command.Order, CanSend);
        if (valid.IsFailure)
            return Result.Failure<SmsProvidersResponse>(valid.Error);

        var now = clock.GetUtcNow().UtcDateTime;
        var existing = await accounts.GetRoutingAsync(ct);
        if (existing is null || !existing.Order.SequenceEqual(command.Order, StringComparer.Ordinal))
        {
            var audit = SmsOperatorAudit.Build(
                command.Operator,
                SmsOperatorAudit.RoutingChanged,
                SmsOperatorAudit.RoutingResource,
                SmsOperatorAudit.RoutingResourceId,
                before: new { order = existing?.Order ?? routing.Order },
                after: new { order = command.Order },
                reason: reason.Value.Value
            );
            if (audit.IsFailure)
                return Result.Failure<SmsProvidersResponse>(audit.Error);

            var policy = SmsRoutingPolicy.Set(
                existing,
                command.Order,
                CanSend,
                command.ActorUserId,
                now,
                code => SmsCodeNumbers.Has(stored, code)
            );
            if (policy.IsFailure)
                return Result.Failure<SmsProvidersResponse>(policy.Error);
            if (existing is null)
                await accounts.AddRoutingAsync(policy.Value, ct);
            await unitOfWork.SaveChangesAsync(ct);
            await SmsOperatorAudit.PublishAsync(bus, audit.Value);
        }

        var codeSending = (existing ?? await accounts.GetRoutingAsync(ct))?.CodeSending ?? routing.CodeSending;
        return Result.Success(SmsProvidersAdminMapping.ToResponse(true, command.Order, codeSending, stored, now));
    }
}

internal static class SmsCodeNumbers
{
    public static bool Has(IReadOnlyList<SmsProviderAccount> accounts, string code) =>
        accounts.FirstOrDefault(account => account.Code == code)?.Field(SmsProviderFields.CodesSenderId) is not null;
}

/// <summary>Un número para todos los SMS o uno aparte para códigos.</summary>
public sealed record SetSmsCodeSendingCommand(
    SmsCodeSending CodeSending,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class SetSmsCodeSendingHandler
{
    public static async Task<Result<SmsProvidersResponse>> Handle(
        SetSmsCodeSendingCommand command,
        ISmsProviderAccountRepository accounts,
        ISmsProviderSecretCipher cipher,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        if (!cipher.IsAvailable)
            return Result.Failure<SmsProvidersResponse>(SmsProvidersAdminErrors.EncryptionKeyMissing);
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<SmsProvidersResponse>(reason.Error);
        if (command.ActorUserId == Guid.Empty)
            return Result.Failure<SmsProvidersResponse>(SmsProviderErrors.ActorRequired);

        var policy = await accounts.GetRoutingAsync(ct);
        if (policy is null)
            return Result.Failure<SmsProvidersResponse>(SmsProviderErrors.RoutingMissing);

        var stored = await accounts.ListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var before = policy.CodeSending;
        var audit = SmsOperatorAudit.Build(
            command.Operator,
            SmsOperatorAudit.CodeSendingChanged,
            SmsOperatorAudit.RoutingResource,
            SmsOperatorAudit.RoutingResourceId,
            before: new { codeSending = before.ToString() },
            after: new { codeSending = command.CodeSending.ToString() },
            reason: reason.Value.Value
        );
        if (audit.IsFailure)
            return Result.Failure<SmsProvidersResponse>(audit.Error);

        var changed = policy.ChangeCodeSending(
            command.CodeSending,
            code => SmsCodeNumbers.Has(stored, code),
            command.ActorUserId,
            now
        );
        if (changed.IsFailure)
            return Result.Failure<SmsProvidersResponse>(changed.Error);

        if (policy.CodeSending != before)
        {
            await unitOfWork.SaveChangesAsync(ct);
            await SmsOperatorAudit.PublishAsync(bus, audit.Value);
        }

        return Result.Success(SmsProvidersAdminMapping.ToResponse(true, policy.Order, policy.CodeSending, stored, now));
    }
}

public sealed record TestSmsProviderCommand(string Code, PlatformOperatorStamp? Operator = null);

public static class TestSmsProviderHandler
{
    public static async Task<Result<SmsProviderConnectionCheck>> Handle(
        TestSmsProviderCommand command,
        ISmsProviderConnectionTester tester,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (SmsProviderDefinitions.For(command.Code) is null)
            return Result.Failure<SmsProviderConnectionCheck>(SmsProviderErrors.NotSupported);

        var check = await tester.TestAsync(command.Code, candidate: null, ct);
        var audit = SmsOperatorAudit.Build(
            command.Operator,
            SmsOperatorAudit.ProviderTested,
            SmsOperatorAudit.ProviderResource,
            command.Code,
            after: new { outcome = check.Outcome.ToString() }
        );
        if (audit.IsFailure)
            return Result.Failure<SmsProviderConnectionCheck>(audit.Error);

        await SmsOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(check);
    }
}

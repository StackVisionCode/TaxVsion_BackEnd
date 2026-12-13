using System.Security.Cryptography;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Connectors.Application.Abstractions;
using TaxVision.Connectors.Domain.Providers;
using TaxVision.Connectors.Domain.Shared;
using Wolverine;
using Wolverine.Attributes;

namespace TaxVision.Connectors.Application.Platform.Providers;

/// <summary>Lo que ve la consola: nunca un secreto, solo si está guardado y sus últimos 4.</summary>
public sealed record MailProviderAppFieldResponse(
    string Name,
    bool IsSecret,
    bool Required,
    bool Configured,
    string? Value,
    string? Hint
);

/// <summary>App reemplazada que todavía atiende buzones.</summary>
public sealed record RetiredMailAppResponse(Guid Id, string ClientId, DateTime RetiredAtUtc, int Connections);

/// <summary><paramref name="Connections"/>: buzones conectados con la app vigente.</summary>
public sealed record MailProviderAppResponse(
    string Code,
    bool Configured,
    DateTime? UpdatedAtUtc,
    Guid? UpdatedByUserId,
    int Connections,
    IReadOnlyList<string> RedirectUrls,
    IReadOnlyList<string> WebhookUrls,
    IReadOnlyList<MailProviderAppFieldResponse> Fields,
    IReadOnlyList<RetiredMailAppResponse> Retired
);

public sealed record MailProviderAppsResponse(IReadOnlyList<MailProviderAppResponse> Providers);

public static class MailProviderAppAdminErrors
{
    public static readonly Error ProviderUnreachable = new(
        "MailProviderApp.Unreachable",
        "The provider couldn't be reached to check the app. Nothing was saved; try again."
    );

    public static Error CredentialsRejected(string? field) =>
        new(
            "MailProviderApp.CredentialsRejected",
            field is null
                ? "The provider rejected this app. Nothing was saved."
                : $"The provider rejected the value of '{field}'. Nothing was saved."
        );
}

internal static class MailProviderAppMapping
{
    public static async Task<MailProviderAppsResponse> ToResponseAsync(
        IMailProviderAppRepository apps,
        IMailProviderUrlReader urls,
        CancellationToken ct
    )
    {
        var stored = await apps.ListAsync(ct);
        var mailboxes = await apps.CountMailboxesAsync(ct);
        return new MailProviderAppsResponse(
            MailProviderAppFields
                .Providers.Select(provider =>
                    ToResponse(provider, stored.Where(app => app.Provider == provider).ToList(), mailboxes, urls)
                )
                .ToList()
        );
    }

    private static MailProviderAppResponse ToResponse(
        ProviderCode provider,
        IReadOnlyList<MailProviderApp> apps,
        IReadOnlyDictionary<(ProviderCode, string), int> mailboxes,
        IMailProviderUrlReader urls
    )
    {
        var current = apps.FirstOrDefault(app => app.Status == MailProviderAppStatus.Current);
        var addresses = urls.For(provider);
        int CountOf(string clientId) => mailboxes.GetValueOrDefault((provider, clientId.ToLowerInvariant()));
        return new MailProviderAppResponse(
            provider.ToString().ToLowerInvariant(),
            current is not null,
            current?.UpdatedAtUtc,
            current?.UpdatedByUserId,
            current is null ? 0 : CountOf(current.ClientId),
            addresses.Redirects,
            addresses.Webhooks,
            MailProviderAppFields
                .For(provider)
                .Select(field => new MailProviderAppFieldResponse(
                    field.Name,
                    field.IsSecret,
                    Required: true,
                    Configured: field.IsSecret ? current is not null : current?.ValueOf(field.Name) is not null,
                    current?.ValueOf(field.Name),
                    field.IsSecret ? current?.SecretHint : null
                ))
                .ToList(),
            apps.Where(app => app.Status == MailProviderAppStatus.Retired)
                .OrderByDescending(app => app.RetiredAtUtc)
                .Select(app => new RetiredMailAppResponse(
                    app.Id,
                    app.ClientId,
                    app.RetiredAtUtc ?? app.UpdatedAtUtc,
                    CountOf(app.ClientId)
                ))
                .ToList()
        );
    }
}

public sealed record GetMailProviderAppsQuery;

public static class GetMailProviderAppsHandler
{
    public static Task<MailProviderAppsResponse> Handle(
        GetMailProviderAppsQuery query,
        IMailProviderAppRepository apps,
        IMailProviderUrlReader urls,
        CancellationToken ct
    ) => MailProviderAppMapping.ToResponseAsync(apps, urls, ct);
}

/// <param name="AppChangeConfirmed">Obligatorio cuando el client id pasa a ser el de otra app.</param>
public sealed record SaveMailProviderAppCommand(
    ProviderCode Provider,
    IReadOnlyDictionary<string, string?> Values,
    string? Reason,
    bool AppChangeConfirmed,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class SaveMailProviderAppHandler
{
    [NonTransactional]
    public static async Task<Result<MailProviderAppsResponse>> Handle(
        SaveMailProviderAppCommand command,
        IMailProviderAppRepository apps,
        IEncryptedSecretProtector protector,
        IMailProviderAppTester tester,
        IMailProviderUrlReader urls,
        IUnitOfWork unitOfWork,
        IOutboxUnit unit,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Todo se valida y se prueba con el proveedor antes de abrir la transacción.
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<MailProviderAppsResponse>(reason.Error);
        if (command.ActorUserId == Guid.Empty)
            return Result.Failure<MailProviderAppsResponse>(MailProviderAppErrors.ActorRequired);

        var stored = (await apps.ListAsync(ct)).Where(app => app.Provider == command.Provider).ToList();
        var current = stored.FirstOrDefault(app => app.Status == MailProviderAppStatus.Current);
        var prepared = MailProviderApp.Prepare(current, command.Provider, command.Values);
        if (prepared.IsFailure)
            return Result.Failure<MailProviderAppsResponse>(prepared.Error);
        var change = prepared.Value;
        if (change.ChangedFields.Count == 0)
            return Result.Success(await MailProviderAppMapping.ToResponseAsync(apps, urls, ct));
        if (change.ReplacesApp && !command.AppChangeConfirmed)
            return Result.Failure<MailProviderAppsResponse>(MailProviderAppErrors.ConfirmationRequired);

        var verified = await VerifyAsync(change, current, protector, tester, ct);
        if (verified.IsFailure)
            return Result.Failure<MailProviderAppsResponse>(verified.Error);

        // Solo nombres de campos: nunca valores.
        var audit = ConnectorsOperatorAudit.Build(
            command.Operator,
            change.ReplacesApp ? ConnectorsOperatorAudit.MailAppReplaced : ConnectorsOperatorAudit.MailAppSaved,
            ConnectorsOperatorAudit.MailAppResource,
            command.Provider.ToString(),
            after: new { changedFields = change.ChangedFields },
            reason: reason.Value.Value
        );
        if (audit.IsFailure)
            return Result.Failure<MailProviderAppsResponse>(audit.Error);

        var now = clock.GetUtcNow().UtcDateTime;
        await unit.RunAsync(
            async (outbox, token) =>
            {
                if (change.ReplacesApp)
                {
                    // Primero se retira la vigente: solo puede haber una por proveedor.
                    current!.Retire(command.ActorUserId, now);
                    await unitOfWork.SaveChangesAsync(token);
                }

                var target = stored.FirstOrDefault(app => app.Is(change.ClientId));
                if (target is null)
                    await apps.AddAsync(
                        MailProviderApp.Register(
                            change,
                            NewNotificationSecret(change),
                            protector,
                            command.ActorUserId,
                            now
                        ),
                        token
                    );
                else
                    target.Apply(change, protector, command.ActorUserId, now);

                await ConnectorsOperatorAudit.PublishAsync(outbox, audit.Value);
                return true;
            },
            ct
        );
        return Result.Success(await MailProviderAppMapping.ToResponseAsync(apps, urls, ct));
    }

    // Graph devuelve este valor en cada aviso: es lo único que prueba que viene de Microsoft.
    private static string? NewNotificationSecret(MailProviderAppChange change) =>
        change.Provider == ProviderCode.Graph ? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) : null;

    private static async Task<Result> VerifyAsync(
        MailProviderAppChange change,
        MailProviderApp? current,
        IEncryptedSecretProtector protector,
        IMailProviderAppTester tester,
        CancellationToken ct
    )
    {
        var secret = change.NewSecret;
        if (secret is null)
        {
            try
            {
                secret = protector.Unprotect(current!.ClientSecret);
            }
            catch (CryptographicException)
            {
                // Cambió la llave del servidor: hay que escribir el secreto de nuevo.
                return Result.Failure(MailProviderAppErrors.FieldRequired(MailProviderAppFields.ClientSecret));
            }
        }

        var check = await tester.TestAsync(change.Provider, change.ClientId, secret, change.DirectoryId, ct);
        return check.Outcome switch
        {
            MailProviderConnectionOutcome.Succeeded => Result.Success(),
            MailProviderConnectionOutcome.Rejected => Result.Failure(
                MailProviderAppAdminErrors.CredentialsRejected(check.RejectedField)
            ),
            _ => Result.Failure(MailProviderAppAdminErrors.ProviderUnreachable),
        };
    }
}

public sealed record TestMailProviderAppCommand(ProviderCode Provider, PlatformOperatorStamp? Operator = null);

public static class TestMailProviderAppHandler
{
    public static async Task<Result<MailProviderConnectionCheck>> Handle(
        TestMailProviderAppCommand command,
        IMailProviderApps apps,
        IMailProviderAppTester tester,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (MailProviderAppFields.For(command.Provider).Count == 0)
            return Result.Failure<MailProviderConnectionCheck>(MailProviderAppErrors.NotSupported);

        var app = apps.Current(command.Provider);
        var check = app.IsFailure
            ? new MailProviderConnectionCheck(MailProviderConnectionOutcome.NotConfigured)
            : await tester.TestAsync(
                command.Provider,
                app.Value.ClientId,
                app.Value.ClientSecret,
                app.Value.DirectoryId,
                ct
            );
        var audit = ConnectorsOperatorAudit.Build(
            command.Operator,
            ConnectorsOperatorAudit.MailAppTested,
            ConnectorsOperatorAudit.MailAppResource,
            command.Provider.ToString(),
            after: new { outcome = check.Outcome.ToString() }
        );
        if (audit.IsFailure)
            return Result.Failure<MailProviderConnectionCheck>(audit.Error);

        await ConnectorsOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(check);
    }
}

/// <summary>Borra una app retirada que ya no atiende ningún buzón.</summary>
public sealed record RemoveRetiredMailAppCommand(
    Guid AppId,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class RemoveRetiredMailAppHandler
{
    public static async Task<Result<MailProviderAppsResponse>> Handle(
        RemoveRetiredMailAppCommand command,
        IMailProviderAppRepository apps,
        IMailProviderUrlReader urls,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<MailProviderAppsResponse>(reason.Error);
        if (command.ActorUserId == Guid.Empty)
            return Result.Failure<MailProviderAppsResponse>(MailProviderAppErrors.ActorRequired);

        var app = await apps.GetAsync(command.AppId, ct);
        if (app is null)
            return Result.Failure<MailProviderAppsResponse>(MailProviderAppErrors.NotFound);
        if (app.Status == MailProviderAppStatus.Current)
            return Result.Failure<MailProviderAppsResponse>(MailProviderAppErrors.IsCurrent);
        var mailboxes = await apps.CountMailboxesAsync(ct);
        if (mailboxes.GetValueOrDefault((app.Provider, app.ClientId.ToLowerInvariant())) > 0)
            return Result.Failure<MailProviderAppsResponse>(MailProviderAppErrors.StillInUse);

        var audit = ConnectorsOperatorAudit.Build(
            command.Operator,
            ConnectorsOperatorAudit.MailAppRemoved,
            ConnectorsOperatorAudit.MailAppResource,
            app.Provider.ToString(),
            reason: reason.Value.Value
        );
        if (audit.IsFailure)
            return Result.Failure<MailProviderAppsResponse>(audit.Error);

        app.MarkRemoved();
        apps.Remove(app);
        await unitOfWork.SaveChangesAsync(ct);
        await ConnectorsOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(await MailProviderAppMapping.ToResponseAsync(apps, urls, ct));
    }
}

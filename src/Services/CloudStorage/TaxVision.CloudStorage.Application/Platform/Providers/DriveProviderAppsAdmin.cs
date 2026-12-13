using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Providers;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Platform.Providers;

/// <summary>Lo que ve la consola: nunca un secreto, solo si está guardado y sus últimos 4.</summary>
public sealed record DriveProviderAppFieldResponse(
    string Name,
    bool IsSecret,
    bool Required,
    bool Configured,
    string? Value,
    string? Hint
);

/// <summary>App reemplazada que todavía atiende drives.</summary>
public sealed record RetiredDriveAppResponse(Guid Id, string ClientId, DateTime RetiredAtUtc, int Connections);

/// <summary><paramref name="Connections"/>: drives conectados con la app vigente.</summary>
public sealed record DriveProviderAppResponse(
    string Code,
    bool Configured,
    DateTime? UpdatedAtUtc,
    Guid? UpdatedByUserId,
    int Connections,
    IReadOnlyList<string> RedirectUrls,
    IReadOnlyList<string> WebhookUrls,
    IReadOnlyList<DriveProviderAppFieldResponse> Fields,
    IReadOnlyList<RetiredDriveAppResponse> Retired
);

public sealed record DriveProviderAppsResponse(IReadOnlyList<DriveProviderAppResponse> Providers);

internal static class DriveProviderAppMapping
{
    public static async Task<DriveProviderAppsResponse> ToResponseAsync(
        IDriveProviderAppRepository apps,
        IDriveProviderUrlReader urls,
        CancellationToken ct
    )
    {
        var stored = await apps.ListAsync(ct);
        var drives = await apps.CountDrivesAsync(ct);
        return new DriveProviderAppsResponse(
            CloudProviderIds
                .All.Select(provider =>
                    ToResponse(provider, stored.Where(app => app.Provider == provider).ToList(), drives, urls)
                )
                .ToList()
        );
    }

    private static DriveProviderAppResponse ToResponse(
        string provider,
        IReadOnlyList<DriveProviderApp> apps,
        IReadOnlyDictionary<(string, string), int> drives,
        IDriveProviderUrlReader urls
    )
    {
        var current = apps.FirstOrDefault(app => app.Status == DriveProviderAppStatus.Current);
        int CountOf(string clientId) => drives.GetValueOrDefault((provider, clientId.ToLowerInvariant()));
        return new DriveProviderAppResponse(
            provider,
            current is not null,
            current?.UpdatedAtUtc,
            current?.UpdatedByUserId,
            current is null ? 0 : CountOf(current.ClientId),
            urls.RedirectsFor(provider),
            [],
            DriveProviderAppFields
                .All.Select(field => new DriveProviderAppFieldResponse(
                    field,
                    DriveProviderAppFields.IsSecret(field),
                    Required: true,
                    Configured: current is not null,
                    DriveProviderAppFields.IsSecret(field) ? null : current?.ClientId,
                    DriveProviderAppFields.IsSecret(field) ? current?.SecretHint : null
                ))
                .ToList(),
            apps.Where(app => app.Status == DriveProviderAppStatus.Retired)
                .OrderByDescending(app => app.RetiredAtUtc)
                .Select(app => new RetiredDriveAppResponse(
                    app.Id,
                    app.ClientId,
                    app.RetiredAtUtc ?? app.UpdatedAtUtc,
                    CountOf(app.ClientId)
                ))
                .ToList()
        );
    }
}

public sealed record GetDriveProviderAppsQuery;

public static class GetDriveProviderAppsHandler
{
    public static Task<DriveProviderAppsResponse> Handle(
        GetDriveProviderAppsQuery query,
        IDriveProviderAppRepository apps,
        IDriveProviderUrlReader urls,
        CancellationToken ct
    ) => DriveProviderAppMapping.ToResponseAsync(apps, urls, ct);
}

/// <param name="AppChangeConfirmed">Obligatorio cuando el client id pasa a ser el de otra app.</param>
public sealed record SaveDriveProviderAppCommand(
    string Provider,
    IReadOnlyDictionary<string, string?> Values,
    string? Reason,
    bool AppChangeConfirmed,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class SaveDriveProviderAppHandler
{
    public static async Task<Result<DriveProviderAppsResponse>> Handle(
        SaveDriveProviderAppCommand command,
        IDriveProviderAppRepository apps,
        ISecretProtector protector,
        IDriveProviderAppTester tester,
        IDriveProviderUrlReader urls,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ISystemClock clock,
        CancellationToken ct
    )
    {
        // Todo se valida y se prueba antes de tocar las apps: Wolverine guarda el DbContext aunque el handler falle.
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<DriveProviderAppsResponse>(reason.Error);
        if (command.ActorUserId == Guid.Empty)
            return Result.Failure<DriveProviderAppsResponse>(DriveProviderAppErrors.ActorRequired);

        var stored = (await apps.ListAsync(ct)).Where(app => app.Provider == command.Provider).ToList();
        var current = stored.FirstOrDefault(app => app.Status == DriveProviderAppStatus.Current);
        var prepared = DriveProviderApp.Prepare(current, command.Provider, command.Values);
        if (prepared.IsFailure)
            return Result.Failure<DriveProviderAppsResponse>(prepared.Error);
        var change = prepared.Value;
        if (change.ChangedFields.Count == 0)
            return Result.Success(await DriveProviderAppMapping.ToResponseAsync(apps, urls, ct));
        if (change.ReplacesApp && !command.AppChangeConfirmed)
            return Result.Failure<DriveProviderAppsResponse>(DriveProviderAppErrors.ConfirmationRequired);

        // Sin cambio de secreto no hay nada que guardar, así que aquí siempre viene uno nuevo.
        var check = await tester.TestAsync(change.Provider, change.ClientId, change.NewSecret!, ct);
        if (check.Outcome != DriveProviderConnectionOutcome.Succeeded)
            return Result.Failure<DriveProviderAppsResponse>(
                check.Outcome == DriveProviderConnectionOutcome.Rejected
                    ? DriveProviderAppErrors.CredentialsRejected(check.RejectedField)
                    : DriveProviderAppErrors.ProviderUnreachable
            );

        // Solo nombres de campos: nunca valores.
        var audit = CloudStorageOperatorAudit.Build(
            command.Operator,
            change.ReplacesApp ? CloudStorageOperatorAudit.DriveAppReplaced : CloudStorageOperatorAudit.DriveAppSaved,
            CloudStorageOperatorAudit.DriveAppResource,
            command.Provider,
            after: new { changedFields = change.ChangedFields },
            reason: reason.Value.Value
        );
        if (audit.IsFailure)
            return Result.Failure<DriveProviderAppsResponse>(audit.Error);

        if (change.ReplacesApp)
        {
            // Primero se retira la vigente (misma transacción): solo puede haber una por proveedor.
            current!.Retire(command.ActorUserId, clock.UtcNow);
            await unitOfWork.SaveChangesAsync(ct);
        }
        if (stored.FirstOrDefault(app => app.Is(change.ClientId)) is { } known)
            known.Apply(change, protector, command.ActorUserId, clock.UtcNow);
        else
            apps.Add(DriveProviderApp.Register(change, protector, command.ActorUserId, clock.UtcNow));

        await unitOfWork.SaveChangesAsync(ct);
        await CloudStorageOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(await DriveProviderAppMapping.ToResponseAsync(apps, urls, ct));
    }
}

public sealed record TestDriveProviderAppCommand(string Provider, PlatformOperatorStamp? Operator = null);

public static class TestDriveProviderAppHandler
{
    public static async Task<Result<DriveProviderConnectionCheck>> Handle(
        TestDriveProviderAppCommand command,
        IDriveProviderApps apps,
        IDriveProviderAppTester tester,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (!CloudProviderIds.IsKnown(command.Provider))
            return Result.Failure<DriveProviderConnectionCheck>(DriveProviderAppErrors.NotSupported);

        var app = apps.Current(command.Provider);
        var check = app.IsFailure
            ? new DriveProviderConnectionCheck(DriveProviderConnectionOutcome.NotConfigured)
            : await tester.TestAsync(command.Provider, app.Value.ClientId, app.Value.ClientSecret, ct);
        var audit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.DriveAppTested,
            CloudStorageOperatorAudit.DriveAppResource,
            command.Provider,
            after: new { outcome = check.Outcome.ToString() }
        );
        if (audit.IsFailure)
            return Result.Failure<DriveProviderConnectionCheck>(audit.Error);

        await CloudStorageOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(check);
    }
}

/// <summary>Borra una app retirada que ya no atiende ningún drive.</summary>
public sealed record RemoveRetiredDriveAppCommand(
    Guid AppId,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class RemoveRetiredDriveAppHandler
{
    public static async Task<Result<DriveProviderAppsResponse>> Handle(
        RemoveRetiredDriveAppCommand command,
        IDriveProviderAppRepository apps,
        IDriveProviderUrlReader urls,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<DriveProviderAppsResponse>(reason.Error);
        if (command.ActorUserId == Guid.Empty)
            return Result.Failure<DriveProviderAppsResponse>(DriveProviderAppErrors.ActorRequired);

        var app = await apps.GetAsync(command.AppId, ct);
        if (app is null)
            return Result.Failure<DriveProviderAppsResponse>(DriveProviderAppErrors.NotFound);
        if (app.Status == DriveProviderAppStatus.Current)
            return Result.Failure<DriveProviderAppsResponse>(DriveProviderAppErrors.IsCurrent);
        var drives = await apps.CountDrivesAsync(ct);
        if (drives.GetValueOrDefault((app.Provider, app.ClientId.ToLowerInvariant())) > 0)
            return Result.Failure<DriveProviderAppsResponse>(DriveProviderAppErrors.StillInUse);

        var audit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.DriveAppRemoved,
            CloudStorageOperatorAudit.DriveAppResource,
            app.Provider,
            reason: reason.Value.Value
        );
        if (audit.IsFailure)
            return Result.Failure<DriveProviderAppsResponse>(audit.Error);

        app.MarkRemoved();
        apps.Remove(app);
        await unitOfWork.SaveChangesAsync(ct);
        await CloudStorageOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(await DriveProviderAppMapping.ToResponseAsync(apps, urls, ct));
    }
}

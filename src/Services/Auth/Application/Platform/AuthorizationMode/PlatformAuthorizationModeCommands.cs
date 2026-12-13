using System.Net;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.AuthorizationMode;

public sealed record PlatformAuthorizationModeResponse(
    long Version,
    string GlobalMode,
    IReadOnlyDictionary<string, string> ServiceModes,
    Guid ChangedByUserId,
    string Reason,
    DateTime ChangedAtUtc
);

public sealed record PlatformAuthorizationModeChangeItem(
    long Version,
    string Before,
    string After,
    string Reason,
    Guid ChangedByUserId,
    DateTime AtUtc
);

public sealed record ChangePlatformAuthorizationModeCommand(
    Guid RequestedByUserId,
    PlatformAuthorizationMode GlobalMode,
    IReadOnlyDictionary<string, PlatformAuthorizationMode>? ServiceModes,
    string? Reason
);

/// <summary>F3-02 (PC-01): Program.cs apaga <see cref="AllowLegacy"/> en Production.</summary>
public sealed class PlatformAuthorizationModeOptions
{
    public bool AllowLegacy { get; set; } = true;
}

public sealed record GetPlatformAuthorizationModeQuery;

public sealed record ListPlatformAuthorizationModeChangesQuery(int Take = 50);

public static class PlatformAuthorizationModeHandlers
{
    public const string ChangedAction = "platform.authorization_mode.changed";
    public const int MaxHistory = 200;

    public static PlatformAuthorizationModeResponse ToResponse(PlatformAuthorizationPolicy policy) =>
        new(
            policy.Version,
            policy.GlobalMode.ToString(),
            ServiceModesOf(policy),
            policy.ChangedByUserId,
            policy.Reason,
            policy.ChangedAtUtc
        );

    public static PlatformAuthorizationModeSnapshot ToSnapshot(PlatformAuthorizationPolicy policy) =>
        new(policy.Version, policy.GlobalMode.ToString(), ServiceModesOf(policy));

    private static Dictionary<string, string> ServiceModesOf(PlatformAuthorizationPolicy policy) =>
        policy.ServiceModes.ToDictionary(entry => entry.Key, entry => entry.Value.ToString());
}

/// <summary>
/// Cambia el modo (V2-F1-L13): guarda y el evento sale por el outbox. Redis lo escribe el consumidor, no este handler
/// (sin doble escritura).
/// </summary>
public static class ChangePlatformAuthorizationModeHandler
{
    public static readonly Error ModeRequiresOwner = new(
        "Platform.ModeRequiresOwner",
        "Only an owner can change the authorization mode."
    );

    public static readonly Error LegacyModeNotAllowed = new(
        "Platform.LegacyModeNotAllowed",
        "Legacy mode cannot be turned on in production."
    );

    public static async Task<Result<PlatformAuthorizationModeResponse>> Handle(
        ChangePlatformAuthorizationModeCommand command,
        IPlatformAuthorizationPolicyRepository policies,
        IPlatformOwners owners,
        IUserRepository users,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<PlatformAuditOptions> auditOptions,
        IOptions<PlatformAuthorizationModeOptions> modeOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        // Pasar a Legacy abre todo a todos los operadores: solo un Owner cambia el modo.
        if (!await owners.IsOwnerAsync(command.RequestedByUserId, ct))
            return Result.Failure<PlatformAuthorizationModeResponse>(ModeRequiresOwner);
        if (!modeOptions.Value.AllowLegacy && AsksForLegacy(command))
            return Result.Failure<PlatformAuthorizationModeResponse>(LegacyModeNotAllowed);

        var now = DateTime.UtcNow;
        var stored = await policies.GetAsync(ct);
        var policy = stored ?? PlatformAuthorizationPolicy.CreateDefault(now);
        var before = PlatformAuthorizationModeHandlers.ToSnapshot(policy);

        var changed = policy.Change(
            command.GlobalMode,
            command.ServiceModes,
            command.Reason,
            command.RequestedByUserId,
            await CountOwnersWithMfaAsync(owners, users, ct),
            now
        );
        if (changed.IsFailure)
            return Result.Failure<PlatformAuthorizationModeResponse>(changed.Error);

        var after = PlatformAuthorizationModeHandlers.ToSnapshot(policy);
        var audit = PlatformOperatorAudit.BuildFor(
            auditOptions.Value,
            command.RequestedByUserId,
            IPAddress.TryParse(request.IpAddress, out var ip) ? ip : null,
            "Auth",
            new PlatformOperatorAction(
                PlatformAuthorizationModeHandlers.ChangedAction,
                "PlatformAuthorizationPolicy",
                policy.Id.ToString()
            )
            {
                CorrelationId = correlation.CorrelationId,
                Reason = policy.Reason,
                Before = before,
                After = after,
            }
        );
        if (audit.IsFailure)
            return Result.Failure<PlatformAuthorizationModeResponse>(audit.Error);

        if (stored is null)
            await policies.AddAsync(policy, ct);
        await unitOfWork.SaveChangesAsync(ct);

        await bus.PublishAsync(
            new PlatformAuthorizationModeChangedIntegrationEvent
            {
                TenantId = PlatformTenant.Id,
                CorrelationId = correlation.CorrelationId,
                Version = after.Version,
                GlobalMode = after.GlobalMode,
                ServiceModes = after.ServiceModes,
            }
        );
        if (audit.Value is not null)
            await bus.PublishAsync(audit.Value);
        return Result.Success(PlatformAuthorizationModeHandlers.ToResponse(policy));
    }

    // Pocos Owners: se revisan uno por uno los activos con MFA.
    private static bool AsksForLegacy(ChangePlatformAuthorizationModeCommand command) =>
        command.GlobalMode == PlatformAuthorizationMode.Legacy
        || command.ServiceModes?.Values.Contains(PlatformAuthorizationMode.Legacy) == true;

    private static async Task<int> CountOwnersWithMfaAsync(
        IPlatformOwners owners,
        IUserRepository users,
        CancellationToken ct
    )
    {
        var count = 0;
        foreach (var ownerId in await owners.GetActiveIdsAsync(ct))
        {
            var owner = await users.GetByIdAsync(ownerId, ct);
            if (owner is { IsActive: true, MfaEnabled: true })
                count++;
        }
        return count;
    }
}

public static class GetPlatformAuthorizationModeHandler
{
    public static async Task<PlatformAuthorizationModeResponse> Handle(
        GetPlatformAuthorizationModeQuery query,
        IPlatformAuthorizationPolicyRepository policies,
        CancellationToken ct
    ) =>
        PlatformAuthorizationModeHandlers.ToResponse(
            await policies.GetReadOnlyAsync(ct) ?? PlatformAuthorizationPolicy.CreateDefault(DateTime.UtcNow)
        );
}

public static class ListPlatformAuthorizationModeChangesHandler
{
    public static async Task<IReadOnlyList<PlatformAuthorizationModeChangeItem>> Handle(
        ListPlatformAuthorizationModeChangesQuery query,
        IPlatformAuthorizationPolicyRepository policies,
        CancellationToken ct
    ) =>
        (await policies.ListChangesAsync(Math.Clamp(query.Take, 1, PlatformAuthorizationModeHandlers.MaxHistory), ct))
            .Select(change => new PlatformAuthorizationModeChangeItem(
                change.Version,
                change.Before,
                change.After,
                change.Reason,
                change.ChangedByUserId,
                change.AtUtc
            ))
            .ToList();
}

/// <summary>Vuelve a Auth por el fanout y escribe la copia en Redis solo si la versión es mayor (idempotente).</summary>
public static class PlatformAuthorizationModeChangedConsumer
{
    public static Task Handle(
        PlatformAuthorizationModeChangedIntegrationEvent changed,
        IPlatformAuthorizationModeStore store,
        CancellationToken ct
    ) =>
        store.WriteIfNewerAsync(
            new PlatformAuthorizationModeSnapshot(changed.Version, changed.GlobalMode, changed.ServiceModes),
            ct
        );
}

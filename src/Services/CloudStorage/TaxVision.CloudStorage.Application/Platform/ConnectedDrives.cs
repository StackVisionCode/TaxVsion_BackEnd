using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.CloudStorage.Domain.Providers;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Platform;

/// <summary>Situación de un drive tal como la lee un operador.</summary>
public enum ConnectedDriveSituation
{
    Connected,

    /// <summary>En pausa, suspendido por el plan o con el permiso retirado: no copia.</summary>
    NeedsAttention,
    Disconnected,
}

public sealed record ConnectedDriveFilter(
    Guid? TenantId,
    string? Provider,
    ConnectedDriveSituation? Situation,
    DateTime? ChangedFromUtc,
    DateTime? ChangedToUtc
);

/// <summary>
/// El drive de una oficina en un proveedor (a lo sumo uno a la vez). La cuenta va enmascarada; nunca hay archivos ni
/// claves. <paramref name="AttentionReason"/>: por qué no copia.
/// </summary>
public sealed record ConnectedDriveItem(
    Guid TenantId,
    string Provider,
    string? MaskedAccount,
    Guid? ConnectedByUserId,
    string Situation,
    string? AttentionReason,
    DateTime? ConnectedAtUtc,
    DateTime LastChangeAtUtc,
    bool UsesPreviousApp,
    int ChangeCount
);

public sealed record ConnectedDriveTotals(int Connected, int NeedsAttention, int Disconnected);

public sealed record ConnectedDrivesResponse(
    ConnectedDriveTotals Totals,
    int Total,
    int Page,
    int Size,
    IReadOnlyList<ConnectedDriveItem> Items
);

public sealed record DriveHistoryItem(
    string State,
    string Reason,
    string? MaskedAccount,
    Guid? ActorUserId,
    DateTime OccurredAtUtc
);

public sealed record ConnectedDriveHistoryResponse(
    Guid TenantId,
    string Provider,
    IReadOnlyList<DriveHistoryItem> Entries
);

/// <summary>Lectura entre oficinas para la consola de plataforma.</summary>
public interface IConnectedDrivesReader
{
    Task<ConnectedDrivesResponse> ListAsync(ConnectedDriveFilter filter, int page, int size, CancellationToken ct);

    Task<ConnectedDriveHistoryResponse> ReadHistoryAsync(Guid tenantId, string provider, int max, CancellationToken ct);
}

public sealed record ListConnectedDrivesQuery(
    ConnectedDriveFilter Filter,
    int Page,
    int Size,
    PlatformOperatorStamp? Operator = null
);

public sealed record GetConnectedDriveHistoryQuery(
    Guid TenantId,
    string Provider,
    PlatformOperatorStamp? Operator = null
);

public static class ConnectedDriveErrors
{
    public static readonly Error Pagination = new(
        "ConnectedDrive.Pagination",
        "Page must be >= 1 and size between 1 and 100."
    );
    public static readonly Error NotFound = new("ConnectedDrive.NotFound", "The connected drive was not found.");
}

/// <summary>Drives conectados y su historial. Cada lectura queda en la auditoría del operador.</summary>
public static class ConnectedDrivesHandler
{
    public const int MaxHistory = 200;

    public static async Task<Result<ConnectedDrivesResponse>> Handle(
        ListConnectedDrivesQuery query,
        IConnectedDrivesReader reader,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (query.Page < 1 || query.Size is < 1 or > 100)
            return Result.Failure<ConnectedDrivesResponse>(ConnectedDriveErrors.Pagination);

        var response = await reader.ListAsync(query.Filter, query.Page, query.Size, ct);
        var audit = CloudStorageOperatorAudit.Build(
            query.Operator,
            CloudStorageOperatorAudit.ConnectedDrivesListed,
            CloudStorageOperatorAudit.ConnectedDriveResource,
            query.Filter.TenantId?.ToString() ?? "all",
            query.Filter.TenantId,
            after: new { rowCount = response.Items.Count, page = query.Page },
            sensitiveRead: true
        );
        if (audit.IsFailure)
            return Result.Failure<ConnectedDrivesResponse>(audit.Error);
        await CloudStorageOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(response);
    }

    public static async Task<Result<ConnectedDriveHistoryResponse>> Handle(
        GetConnectedDriveHistoryQuery query,
        IConnectedDrivesReader reader,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (!CloudProviderIds.IsKnown(query.Provider))
            return Result.Failure<ConnectedDriveHistoryResponse>(ConnectedDriveErrors.NotFound);
        var history = await reader.ReadHistoryAsync(query.TenantId, query.Provider, MaxHistory, ct);
        if (history.Entries.Count == 0)
            return Result.Failure<ConnectedDriveHistoryResponse>(ConnectedDriveErrors.NotFound);

        var audit = CloudStorageOperatorAudit.Build(
            query.Operator,
            CloudStorageOperatorAudit.ConnectedDriveHistoryRead,
            CloudStorageOperatorAudit.ConnectedDriveResource,
            query.Provider,
            query.TenantId,
            after: new { rowCount = history.Entries.Count },
            sensitiveRead: true
        );
        if (audit.IsFailure)
            return Result.Failure<ConnectedDriveHistoryResponse>(audit.Error);
        await CloudStorageOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(history);
    }
}

using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using Wolverine;

namespace TaxVision.Connectors.Application.Platform;

/// <summary>Situación de una cuenta tal como la lee un operador.</summary>
public enum ConnectedMailboxSituation
{
    Connected,
    NeedsAttention,
    Disconnected,
}

public sealed record ConnectedMailboxFilter(
    Guid? TenantId,
    ProviderCode? Provider,
    ConnectedMailboxSituation? Situation,
    bool? OfficeOwned,
    DateTime? ChangedFromUtc,
    DateTime? ChangedToUtc
);

/// <summary>Una cuenta de correo conectada alguna vez. La dirección va enmascarada y nunca hay contenido ni claves.</summary>
public sealed record ConnectedMailboxItem(
    Guid AccountId,
    Guid TenantId,
    string Provider,
    string MaskedAddress,
    bool IsOffice,
    Guid? OwnerUserId,
    Guid ConnectedByUserId,
    string Situation,
    string? AttentionReason,
    DateTime AddedAtUtc,
    DateTime? ConnectedAtUtc,
    DateTime LastActivityAtUtc,
    bool UsesPreviousApp,
    int ChangeCount
);

public sealed record ConnectedMailboxTotals(int Connected, int NeedsAttention, int Disconnected);

public sealed record ConnectedMailboxesResponse(
    ConnectedMailboxTotals Totals,
    int Total,
    int Page,
    int Size,
    IReadOnlyList<ConnectedMailboxItem> Items
);

public sealed record MailboxHistoryItem(string Event, string? Reason, Guid? ActorUserId, DateTime OccurredAtUtc);

public sealed record ConnectedMailboxHistoryResponse(
    Guid AccountId,
    Guid TenantId,
    IReadOnlyList<MailboxHistoryItem> Entries
);

/// <summary>Lectura entre oficinas para la consola de plataforma.</summary>
public interface IConnectedMailboxesReader
{
    Task<ConnectedMailboxesResponse> ListAsync(ConnectedMailboxFilter filter, int page, int size, CancellationToken ct);

    Task<ConnectedMailboxHistoryResponse?> FindHistoryAsync(Guid accountId, int max, CancellationToken ct);
}

public sealed record ListConnectedMailboxesQuery(
    ConnectedMailboxFilter Filter,
    int Page,
    int Size,
    PlatformOperatorStamp? Operator = null
);

public sealed record GetConnectedMailboxHistoryQuery(Guid AccountId, PlatformOperatorStamp? Operator = null);

public static class ConnectedMailboxErrors
{
    public static readonly Error Pagination = new(
        "ConnectedMailbox.Pagination",
        "Page must be >= 1 and size between 1 and 100."
    );
    public static readonly Error NotFound = new("ConnectedMailbox.NotFound", "The connected account was not found.");
}

/// <summary>Cuentas de correo conectadas y su historial. Cada lectura queda en la auditoría del operador.</summary>
public static class ConnectedMailboxesHandler
{
    public const int MaxHistory = 200;

    public static async Task<Result<ConnectedMailboxesResponse>> Handle(
        ListConnectedMailboxesQuery query,
        IConnectedMailboxesReader reader,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (query.Page < 1 || query.Size is < 1 or > 100)
            return Result.Failure<ConnectedMailboxesResponse>(ConnectedMailboxErrors.Pagination);

        var response = await reader.ListAsync(query.Filter, query.Page, query.Size, ct);
        var audit = ConnectorsOperatorAudit.Build(
            query.Operator,
            ConnectorsOperatorAudit.ConnectedMailboxesListed,
            ConnectorsOperatorAudit.ConnectedMailboxResource,
            query.Filter.TenantId?.ToString() ?? "all",
            after: new { rowCount = response.Items.Count, page = query.Page },
            sensitiveRead: true,
            targetTenantId: query.Filter.TenantId
        );
        if (audit.IsFailure)
            return Result.Failure<ConnectedMailboxesResponse>(audit.Error);
        await ConnectorsOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(response);
    }

    public static async Task<Result<ConnectedMailboxHistoryResponse>> Handle(
        GetConnectedMailboxHistoryQuery query,
        IConnectedMailboxesReader reader,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var history = await reader.FindHistoryAsync(query.AccountId, MaxHistory, ct);
        if (history is null)
            return Result.Failure<ConnectedMailboxHistoryResponse>(ConnectedMailboxErrors.NotFound);

        var audit = ConnectorsOperatorAudit.Build(
            query.Operator,
            ConnectorsOperatorAudit.ConnectedMailboxHistoryRead,
            ConnectorsOperatorAudit.ConnectedMailboxResource,
            query.AccountId.ToString(),
            after: new { rowCount = history.Entries.Count },
            sensitiveRead: true,
            targetTenantId: history.TenantId
        );
        if (audit.IsFailure)
            return Result.Failure<ConnectedMailboxHistoryResponse>(audit.Error);
        await ConnectorsOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(history);
    }
}

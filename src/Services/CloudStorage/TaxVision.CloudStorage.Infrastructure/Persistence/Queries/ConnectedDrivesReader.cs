using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Queries;

/// <summary>
/// Consulta de plataforma entre oficinas: el filtro va explícito. Sale del historial, que sobrevive a la conexión. Una
/// oficina tiene a lo sumo un drive por proveedor, así que el resumen se arma en memoria.
/// </summary>
public sealed class ConnectedDrivesReader(CloudStorageDbContext db) : IConnectedDrivesReader
{
    private sealed record Change(
        Guid TenantId,
        string Provider,
        CloudConnectionState ToState,
        CloudConnectionStateReason Reason,
        string Actor,
        string? MaskedAccount,
        DateTime OccurredAtUtc
    );

    public async Task<ConnectedDrivesResponse> ListAsync(
        ConnectedDriveFilter filter,
        int page,
        int size,
        CancellationToken ct
    )
    {
        var drives = (await ChangesAsync(filter.TenantId, filter.Provider, ct))
            .GroupBy(change => (change.TenantId, change.Provider))
            .Where(changes => ChangedWithin(changes, filter))
            .Select(ToItem)
            .ToList();

        int CountOf(ConnectedDriveSituation situation) =>
            drives.Count(drive => drive.Situation == situation.ToString());
        var totals = new ConnectedDriveTotals(
            CountOf(ConnectedDriveSituation.Connected),
            CountOf(ConnectedDriveSituation.NeedsAttention),
            CountOf(ConnectedDriveSituation.Disconnected)
        );

        var listed = filter.Situation is { } situation
            ? drives.Where(drive => drive.Situation == situation.ToString()).ToList()
            : drives;
        var items = listed
            .OrderByDescending(drive => drive.LastChangeAtUtc)
            .ThenBy(drive => drive.TenantId)
            .ThenBy(drive => drive.Provider, StringComparer.Ordinal)
            .Skip((page - 1) * size)
            .Take(size)
            .ToList();
        return new ConnectedDrivesResponse(totals, listed.Count, page, size, await MarkPreviousAppsAsync(items, ct));
    }

    public async Task<ConnectedDriveHistoryResponse> ReadHistoryAsync(
        Guid tenantId,
        string provider,
        int max,
        CancellationToken ct
    )
    {
        var changes = Newest(await ChangesAsync(tenantId, provider, ct)).Take(max);
        return new ConnectedDriveHistoryResponse(
            tenantId,
            provider,
            changes
                .Select(change => new DriveHistoryItem(
                    change.ToState.ToString(),
                    change.Reason.ToString(),
                    change.MaskedAccount,
                    UserOf(change),
                    change.OccurredAtUtc
                ))
                .ToList()
        );
    }

    private Task<List<Change>> ChangesAsync(Guid? tenantId, string? provider, CancellationToken ct) =>
        // IgnoreQueryFilters: consulta de plataforma entre oficinas, protegida por permiso.
        db
            .CloudConnectionAuditEntries.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(entry =>
                (tenantId == null || entry.TenantId == tenantId) && (provider == null || entry.Provider == provider)
            )
            .Select(entry => new Change(
                entry.TenantId,
                entry.Provider,
                entry.ToState,
                entry.Reason,
                entry.Actor,
                entry.MaskedAccount,
                entry.OccurredAtUtc
            ))
            .ToListAsync(ct);

    // Al volver a conectar, la salida de la anterior y la entrada de la nueva llevan casi la misma hora.
    private static IOrderedEnumerable<Change> Newest(IEnumerable<Change> changes) =>
        changes
            .OrderByDescending(change => change.OccurredAtUtc)
            .ThenBy(change => change.ToState == CloudConnectionState.Disconnected);

    private static bool ChangedWithin(IEnumerable<Change> changes, ConnectedDriveFilter filter) =>
        (filter.ChangedFromUtc is null && filter.ChangedToUtc is null)
        || changes.Any(change =>
            change.OccurredAtUtc >= (filter.ChangedFromUtc ?? DateTime.MinValue)
            && change.OccurredAtUtc < (filter.ChangedToUtc ?? DateTime.MaxValue)
        );

    private static ConnectedDriveItem ToItem(IGrouping<(Guid TenantId, string Provider), Change> changes)
    {
        var newest = Newest(changes).ToList();
        var last = newest[0];
        var connected = newest.FirstOrDefault(change => change.Reason == CloudConnectionStateReason.Connected);
        var situation = SituationOf(last.ToState);
        return new ConnectedDriveItem(
            changes.Key.TenantId,
            changes.Key.Provider,
            newest.Select(change => change.MaskedAccount).FirstOrDefault(account => account is not null),
            connected is null ? null : UserOf(connected),
            situation.ToString(),
            situation == ConnectedDriveSituation.NeedsAttention ? last.Reason.ToString() : null,
            connected?.OccurredAtUtc,
            last.OccurredAtUtc,
            UsesPreviousApp: false,
            newest.Count
        );
    }

    private async Task<IReadOnlyList<ConnectedDriveItem>> MarkPreviousAppsAsync(
        List<ConnectedDriveItem> items,
        CancellationToken ct
    )
    {
        var tenants = items.Select(item => item.TenantId).Distinct().ToList();
        // IgnoreQueryFilters: consulta de plataforma entre oficinas, protegida por permiso.
        var used = await db
            .CloudConnections.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(connection => tenants.Contains(connection.TenantId) && connection.ClientId != null)
            .Select(connection => new
            {
                connection.TenantId,
                connection.Provider,
                connection.ClientId,
            })
            .ToListAsync(ct);
        var current = await db
            .DriveProviderApps.AsNoTracking()
            .Where(app => app.Status == DriveProviderAppStatus.Current)
            .ToDictionaryAsync(app => app.Provider, ct);
        return items
            .Select(item =>
                item with
                {
                    UsesPreviousApp =
                        item.Situation != nameof(ConnectedDriveSituation.Disconnected)
                        && current.TryGetValue(item.Provider, out var app)
                        && used.Any(row =>
                            row.TenantId == item.TenantId && row.Provider == item.Provider && !app.Is(row.ClientId!)
                        ),
                }
            )
            .ToList();
    }

    private static Guid? UserOf(Change change) => Guid.TryParse(change.Actor, out var userId) ? userId : null;

    private static ConnectedDriveSituation SituationOf(CloudConnectionState state) =>
        state switch
        {
            CloudConnectionState.Active => ConnectedDriveSituation.Connected,
            CloudConnectionState.Disconnected => ConnectedDriveSituation.Disconnected,
            _ => ConnectedDriveSituation.NeedsAttention,
        };
}

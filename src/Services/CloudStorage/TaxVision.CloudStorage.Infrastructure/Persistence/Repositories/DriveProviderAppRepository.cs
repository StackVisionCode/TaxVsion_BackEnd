using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Platform.Providers;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;

public sealed class DriveProviderAppRepository(CloudStorageDbContext db) : IDriveProviderAppRepository
{
    public async Task<IReadOnlyList<DriveProviderApp>> ListAsync(CancellationToken ct) =>
        await db.DriveProviderApps.OrderBy(app => app.CreatedAtUtc).ToListAsync(ct);

    public Task<DriveProviderApp?> GetAsync(Guid id, CancellationToken ct) =>
        db.DriveProviderApps.FirstOrDefaultAsync(app => app.Id == id, ct);

    public void Add(DriveProviderApp app) => db.DriveProviderApps.Add(app);

    public void Remove(DriveProviderApp app) => db.DriveProviderApps.Remove(app);

    public async Task<IReadOnlyDictionary<(string Provider, string ClientId), int>> CountDrivesAsync(
        CancellationToken ct
    )
    {
        // IgnoreQueryFilters: cuenta los drives de todas las oficinas por app.
        var rows = await db
            .CloudConnections.IgnoreQueryFilters()
            .Where(connection =>
                connection.State == CloudConnectionState.Active
                || connection.State == CloudConnectionState.Suspended
                || connection.State == CloudConnectionState.Paused
            )
            .GroupBy(connection => new { connection.Provider, connection.ClientId })
            .Select(group => new
            {
                group.Key.Provider,
                group.Key.ClientId,
                Count = group.Count(),
            })
            .ToListAsync(ct);
        if (rows.Count == 0)
            return new Dictionary<(string, string), int>();

        // Sin anotar cuentan para la más antigua, la misma que usan.
        var oldest = (await ListAsync(ct)).GroupBy(app => app.Provider).ToDictionary(g => g.Key, g => g.First());
        return rows.Select(row => (row.Provider, ClientId: row.ClientId ?? ClientIdOf(oldest, row.Provider), row.Count))
            .GroupBy(row => (row.Provider, row.ClientId.ToLowerInvariant()))
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Count));
    }

    public Task<int> TagUntaggedConnectionsAsync(string provider, string clientId, CancellationToken ct) =>
        // IgnoreQueryFilters: anota la app de los drives de todas las oficinas.
        db
            .CloudConnections.IgnoreQueryFilters()
            .Where(connection => connection.Provider == provider && connection.ClientId == null)
            .ExecuteUpdateAsync(set => set.SetProperty(connection => connection.ClientId, clientId), ct);

    private static string ClientIdOf(Dictionary<string, DriveProviderApp> oldest, string provider) =>
        oldest.TryGetValue(provider, out var app) ? app.ClientId : string.Empty;
}

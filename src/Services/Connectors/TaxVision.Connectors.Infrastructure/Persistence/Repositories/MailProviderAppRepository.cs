using Microsoft.EntityFrameworkCore;
using TaxVision.Connectors.Application.Platform.Providers;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Providers;
using TaxVision.Connectors.Domain.Shared;

namespace TaxVision.Connectors.Infrastructure.Persistence.Repositories;

public sealed class MailProviderAppRepository(ConnectorsDbContext db) : IMailProviderAppRepository
{
    public async Task<IReadOnlyList<MailProviderApp>> ListAsync(CancellationToken ct) =>
        await db.MailProviderApps.OrderBy(app => app.CreatedAtUtc).ToListAsync(ct);

    public Task<MailProviderApp?> GetAsync(Guid id, CancellationToken ct) =>
        db.MailProviderApps.FirstOrDefaultAsync(app => app.Id == id, ct);

    public async Task AddAsync(MailProviderApp app, CancellationToken ct) =>
        await db.MailProviderApps.AddAsync(app, ct);

    public void Remove(MailProviderApp app) => db.MailProviderApps.Remove(app);

    // Todo lo que no esté desconectado cuenta: una conexión vencida aún puede recuperarse con su app.
    public async Task<IReadOnlyDictionary<(ProviderCode Provider, string ClientId), int>> CountMailboxesAsync(
        CancellationToken ct
    )
    {
        var rows = await db
            .OAuthConnections.AsNoTracking()
            .Where(c => c.Status != OAuthConnectionStatus.Revoked)
            .Join(
                // IgnoreQueryFilters: cuenta los buzones de todas las oficinas por app.
                db.TenantEmailAccounts.IgnoreQueryFilters()
                    .Where(a => a.Status != TenantEmailAccountStatus.Disconnected),
                connection => connection.AccountId,
                account => account.Id,
                (connection, _) => connection
            )
            .GroupBy(connection => new { connection.ProviderCode, connection.ClientId })
            .Select(group => new
            {
                group.Key.ProviderCode,
                group.Key.ClientId,
                Count = group.Count(),
            })
            .ToListAsync(ct);
        return rows.GroupBy(row => (row.ProviderCode, row.ClientId.ToLowerInvariant()))
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Count));
    }
}

using Microsoft.EntityFrameworkCore;
using TaxVision.Connectors.Application.Platform;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Providers;

namespace TaxVision.Connectors.Infrastructure.Persistence.Queries;

/// <summary>Consulta de plataforma entre oficinas: el filtro va explícito. La dirección sale ya enmascarada.</summary>
public sealed class ConnectedMailboxesReader(ConnectorsDbContext db) : IConnectedMailboxesReader
{
    public async Task<ConnectedMailboxesResponse> ListAsync(
        ConnectedMailboxFilter filter,
        int page,
        int size,
        CancellationToken ct
    )
    {
        var matching = Matching(filter);
        // Los totales no dependen de la situación elegida: son las pestañas de la pantalla.
        var byStatus = await matching
            .GroupBy(account => account.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToListAsync(ct);
        int CountOf(ConnectedMailboxSituation situation) =>
            byStatus.Where(row => SituationOf(row.Status) == situation).Sum(row => row.Count);
        var totals = new ConnectedMailboxTotals(
            CountOf(ConnectedMailboxSituation.Connected),
            CountOf(ConnectedMailboxSituation.NeedsAttention),
            CountOf(ConnectedMailboxSituation.Disconnected)
        );

        var listed = filter.Situation is { } situation ? WithSituation(matching, situation) : matching;
        var accounts = await listed
            .OrderByDescending(account => account.ConnectedAtUtc ?? account.CreatedAtUtc)
            .ThenBy(account => account.Id)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        var ids = accounts.Select(account => account.Id).ToList();
        var history = (
            // IgnoreQueryFilters: consulta de plataforma entre oficinas, protegida por permiso.
            await db
                .MailboxHistory.IgnoreQueryFilters()
                .AsNoTracking()
                .Where(entry => ids.Contains(entry.AccountId))
                .Select(entry => new
                {
                    entry.AccountId,
                    entry.Event,
                    entry.Reason,
                    entry.OccurredAtUtc,
                })
                .ToListAsync(ct)
        ).ToLookup(entry => entry.AccountId);
        // IgnoreQueryFilters: consulta de plataforma entre oficinas, protegida por permiso.
        var apps = await db
            .OAuthConnections.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(connection => ids.Contains(connection.AccountId))
            .Select(connection => new { connection.AccountId, connection.ClientId })
            .ToDictionaryAsync(connection => connection.AccountId, connection => connection.ClientId, ct);
        var current = await db
            .MailProviderApps.AsNoTracking()
            .Where(app => app.Status == MailProviderAppStatus.Current)
            .ToDictionaryAsync(app => app.Provider, ct);

        var items = accounts
            .Select(account =>
            {
                var changes = history[account.Id];
                var situationNow = SituationOf(account.Status);
                return new ConnectedMailboxItem(
                    account.Id,
                    account.TenantId,
                    account.ProviderCode.ToString(),
                    Mask(account.EmailAddress),
                    account.IsOffice,
                    account.OwnerUserId,
                    account.CreatedByUserId,
                    situationNow.ToString(),
                    situationNow == ConnectedMailboxSituation.NeedsAttention
                        ? changes
                            .Where(entry => entry.Event == MailboxHistoryEvent.ConnectionLost)
                            .OrderByDescending(entry => entry.OccurredAtUtc)
                            .FirstOrDefault()
                            ?.Reason?.ToString()
                        : null,
                    account.CreatedAtUtc,
                    account.ConnectedAtUtc,
                    account.LastActivityAtUtc,
                    apps.TryGetValue(account.Id, out var clientId)
                        && current.TryGetValue(account.ProviderCode, out var app)
                        && !app.Is(clientId),
                    changes.Count()
                );
            })
            .ToList();

        var total = filter.Situation is { } only ? CountOf(only) : byStatus.Sum(row => row.Count);
        return new ConnectedMailboxesResponse(totals, total, page, size, items);
    }

    public async Task<ConnectedMailboxHistoryResponse?> FindHistoryAsync(Guid accountId, int max, CancellationToken ct)
    {
        // IgnoreQueryFilters: consulta de plataforma entre oficinas, protegida por permiso.
        var tenantId = await db
            .TenantEmailAccounts.IgnoreQueryFilters()
            .Where(account => account.Id == accountId)
            .Select(account => (Guid?)account.TenantId)
            .SingleOrDefaultAsync(ct);
        if (tenantId is null)
            return null;

        // IgnoreQueryFilters: consulta de plataforma entre oficinas, protegida por permiso.
        var entries = await db
            .MailboxHistory.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(entry => entry.AccountId == accountId)
            .OrderByDescending(entry => entry.OccurredAtUtc)
            .ThenByDescending(entry => entry.Event)
            .Take(max)
            .ToListAsync(ct);
        return new ConnectedMailboxHistoryResponse(
            accountId,
            tenantId.Value,
            entries
                .Select(entry => new MailboxHistoryItem(
                    entry.Event.ToString(),
                    entry.Reason?.ToString(),
                    entry.ActorUserId,
                    entry.OccurredAtUtc
                ))
                .ToList()
        );
    }

    // Un borrador nunca llegó a conectarse.
    private IQueryable<TenantEmailAccount> Matching(ConnectedMailboxFilter filter)
    {
        // IgnoreQueryFilters: consulta de plataforma entre oficinas, protegida por permiso.
        var accounts = db
            .TenantEmailAccounts.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(account => account.Status != TenantEmailAccountStatus.Draft);
        if (filter.TenantId is { } tenantId)
            accounts = accounts.Where(account => account.TenantId == tenantId);
        if (filter.Provider is { } provider)
            accounts = accounts.Where(account => account.ProviderCode == provider);
        if (filter.OfficeOwned is { } officeOwned)
            accounts = accounts.Where(account => (account.OwnerUserId == null) == officeOwned);
        if (filter.ChangedFromUtc is not null || filter.ChangedToUtc is not null)
        {
            // IgnoreQueryFilters: consulta de plataforma entre oficinas, protegida por permiso.
            var changes = db.MailboxHistory.IgnoreQueryFilters();
            var from = filter.ChangedFromUtc ?? DateTime.MinValue;
            var to = filter.ChangedToUtc ?? DateTime.MaxValue;
            accounts = accounts.Where(account =>
                changes.Any(entry =>
                    entry.AccountId == account.Id && entry.OccurredAtUtc >= from && entry.OccurredAtUtc < to
                )
            );
        }
        return accounts;
    }

    private static IQueryable<TenantEmailAccount> WithSituation(
        IQueryable<TenantEmailAccount> accounts,
        ConnectedMailboxSituation situation
    ) =>
        situation switch
        {
            ConnectedMailboxSituation.Connected => accounts.Where(account =>
                account.Status == TenantEmailAccountStatus.Connected
                || account.Status == TenantEmailAccountStatus.Active
            ),
            ConnectedMailboxSituation.NeedsAttention => accounts.Where(account =>
                account.Status == TenantEmailAccountStatus.Error
            ),
            _ => accounts.Where(account => account.Status == TenantEmailAccountStatus.Disconnected),
        };

    private static ConnectedMailboxSituation SituationOf(TenantEmailAccountStatus status) =>
        status switch
        {
            TenantEmailAccountStatus.Error => ConnectedMailboxSituation.NeedsAttention,
            TenantEmailAccountStatus.Disconnected => ConnectedMailboxSituation.Disconnected,
            _ => ConnectedMailboxSituation.Connected,
        };

    // Igual que Auth: la primera letra y el dominio.
    private static string Mask(string address)
    {
        var at = address.IndexOf('@');
        return at <= 0 ? "***" : $"{address[0]}***{address[at..]}";
    }
}

using Microsoft.EntityFrameworkCore;
using TaxVision.Connectors.Application.Platform;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Domain.Watch;

namespace TaxVision.Connectors.Infrastructure.Persistence.Queries;

public sealed class MailboxHealthReader(ConnectorsDbContext db) : IMailboxHealthReader
{
    private sealed record MailboxRow(
        Guid TenantId,
        Guid AccountId,
        ProviderCode Provider,
        TenantEmailAccountStatus Status,
        bool IsOffice,
        DateTime LastActivityAtUtc,
        OAuthConnectionStatus? OAuthStatus,
        ProviderWatchStatus? WatchStatus,
        DateTime? WatchExpiresAtUtc,
        int WatchFailureCount
    );

    public async Task<IReadOnlyList<MailboxHealthCounts>> CountByTenantAsync(DateTime nowUtc, CancellationToken ct)
    {
        var rows = await LoadAsync(null, ct);
        return rows.GroupBy(row => row.TenantId)
            .Select(group => new MailboxHealthCounts(
                group.Key,
                group.Count(),
                group.Count(IsLive),
                group.Count(row => row.Status == TenantEmailAccountStatus.Error),
                group.Count(IsRefreshFailed),
                group.Count(row => IsWatchExpired(row, nowUtc)),
                group.Count(row => row.WatchStatus == ProviderWatchStatus.Failed)
            ))
            .ToList();
    }

    public async Task<IReadOnlyList<TenantMailboxHealthItem>> ListForTenantAsync(
        Guid tenantId,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var rows = await LoadAsync(tenantId, ct);
        return rows.OrderBy(row => row.AccountId)
            .Select(row => new TenantMailboxHealthItem(
                row.AccountId,
                row.Provider.ToString(),
                row.Status.ToString(),
                row.IsOffice,
                row.OAuthStatus?.ToString(),
                IsWatchExpired(row, nowUtc) ? nameof(ProviderWatchStatus.Expired) : row.WatchStatus?.ToString(),
                row.WatchExpiresAtUtc,
                row.WatchFailureCount,
                row.LastActivityAtUtc
            ))
            .ToList();
    }

    // Cross-tenant a propósito (consulta de plataforma): el filtro va explícito. Sin borradores ni desconectados.
    private async Task<List<MailboxRow>> LoadAsync(Guid? tenantId, CancellationToken ct)
    {
        var query =
            from account in db.TenantEmailAccounts.IgnoreQueryFilters().AsNoTracking()
            where
                account.Status != TenantEmailAccountStatus.Draft
                && account.Status != TenantEmailAccountStatus.Disconnected
                && (tenantId == null || account.TenantId == tenantId)
            let connection = db
                .OAuthConnections.IgnoreQueryFilters()
                .Where(c => c.AccountId == account.Id)
                .OrderByDescending(c => c.AuthorizedAtUtc)
                .FirstOrDefault()
            let watch = db
                .ProviderWatchSubscriptions.IgnoreQueryFilters()
                .Where(w => w.AccountId == account.Id && w.Status != ProviderWatchStatus.Removed)
                .FirstOrDefault()
            select new MailboxRow(
                account.TenantId,
                account.Id,
                account.ProviderCode,
                account.Status,
                account.OwnerUserId == null,
                account.LastActivityAtUtc,
                connection == null ? null : connection.Status,
                watch == null ? null : watch.Status,
                watch == null ? null : watch.ExpiresAtUtc,
                watch == null ? 0 : watch.FailureCount
            );

        return await query.ToListAsync(ct);
    }

    private static bool IsLive(MailboxRow row) =>
        row.Status is TenantEmailAccountStatus.Connected or TenantEmailAccountStatus.Active;

    private static bool IsRefreshFailed(MailboxRow row) => row.OAuthStatus == OAuthConnectionStatus.Expired;

    private static bool IsWatchExpired(MailboxRow row, DateTime nowUtc) =>
        row.WatchStatus == ProviderWatchStatus.Expired
        || (row.WatchStatus == ProviderWatchStatus.Active && row.WatchExpiresAtUtc <= nowUtc);
}

using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Quotas;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Application.OAuth;
using TaxVision.Connectors.Application.Purge;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Audit;
using TaxVision.Connectors.Domain.Permissions;
using TaxVision.Connectors.Domain.RateLimiting;
using TaxVision.Connectors.Domain.Sending;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Domain.Sync;
using TaxVision.Connectors.Domain.Watch;
using TaxVision.Connectors.Infrastructure.Persistence;

namespace TaxVision.Connectors.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra todo lo de la oficina en la base de Connectors (sin excepciones legales). Las tablas hijas cuelgan
/// del buzón por AccountId, sin TenantId propio. El tope de buzones (<c>MailboxQuotaPolicies</c>) es de plataforma.
/// </summary>
public sealed class ConnectorsTenantPurgeParticipant(
    ConnectorsDbContext db,
    IOAuthProviderClientFactory clientFactory,
    IEncryptedSecretProtector protector,
    ILogger<ConnectorsTenantPurgeParticipant> logger
) : IConnectorsTenantPurgeParticipant
{
    private readonly List<(TenantEmailAccount Account, OAuthConnection Connection)> _grants = [];

    /// <summary>Entidades que se borran (hijas primero).</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(OAuthToken),
        typeof(OAuthConnection),
        typeof(ImapCredentials),
        typeof(SmtpCredentials),
        typeof(ProviderWatchSubscription),
        typeof(ProviderSyncCursor),
        typeof(ProviderMessageFetchFailure),
        typeof(ProviderConnectionAuditLog),
        typeof(MailboxHistoryEntry),
        typeof(OutboundSendReceipt),
        typeof(TenantEmailAccount),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
        typeof(QuotaReservation),
        typeof(QuotaCounter),
    ];

    /// <summary>Entidades con TenantId que se conservan.</summary>
    public static IReadOnlyList<Type> RetainedEntities { get; } = [];

    public string Service => "Connectors";

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        var accounts = db.TenantEmailAccounts.IgnoreQueryFilters().Where(a => a.TenantId == tenantId);
        var accountIds = accounts.Select(a => a.Id);
        var connections = db.OAuthConnections.Where(c => accountIds.Contains(c.AccountId));

        // Grants vivos en memoria: se revocan en el proveedor cuando el borrado ya está confirmado.
        var accountList = await accounts.AsNoTracking().ToListAsync(ct);
        var connectionList = await connections
            .AsNoTracking()
            .Include(c => c.Token)
            .Where(c => c.Status != OAuthConnectionStatus.Revoked)
            .ToListAsync(ct);
        _grants.Clear();
        _grants.AddRange(
            connectionList
                .Where(c => c.Token is not null)
                .Join(accountList, c => c.AccountId, a => a.Id, (c, a) => (a, c))
        );

        long deleted = 0;
        deleted += await db.Set<OAuthToken>()
            .Where(t => connections.Select(c => c.Id).Contains(t.ConnectionId))
            .ExecuteDeleteAsync(ct);
        deleted += await connections.ExecuteDeleteAsync(ct);
        deleted += await db.ImapCredentials.Where(c => accountIds.Contains(c.AccountId)).ExecuteDeleteAsync(ct);
        deleted += await db.SmtpCredentials.Where(c => accountIds.Contains(c.AccountId)).ExecuteDeleteAsync(ct);
        deleted += await db
            .ProviderWatchSubscriptions.Where(w => accountIds.Contains(w.AccountId))
            .ExecuteDeleteAsync(ct);
        deleted += await db.ProviderSyncCursors.Where(c => accountIds.Contains(c.AccountId)).ExecuteDeleteAsync(ct);
        deleted += await db
            .ProviderMessageFetchFailures.Where(f => accountIds.Contains(f.AccountId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .ProviderConnectionAuditLogs.Where(l => accountIds.Contains(l.AccountId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .OutboundSendReceipts.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        // IgnoreQueryFilters: la purga corre sin usuario; la oficina va en el predicado.
        deleted += await db
            .MailboxHistory.IgnoreQueryFilters()
            .Where(e => e.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await accounts.ExecuteDeleteAsync(ct);
        deleted += await db
            .UserPermissionsProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .RolePermissionsProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TenantPlanCodeProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<QuotaReservation>().Where(r => r.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db.Set<QuotaCounter>().Where(c => c.TenantId == tenantId).ExecuteDeleteAsync(ct);

        return new TenantPurgeOutcome(deleted);
    }

    public async Task<int> RevokeProviderGrantsAsync(CancellationToken ct)
    {
        var revoked = 0;
        foreach (var (account, connection) in _grants)
        {
            if (await ProviderGrantRevocation.TryRevokeAsync(account, connection, clientFactory, protector, logger, ct))
                revoked++;
        }

        _grants.Clear();
        return revoked;
    }
}

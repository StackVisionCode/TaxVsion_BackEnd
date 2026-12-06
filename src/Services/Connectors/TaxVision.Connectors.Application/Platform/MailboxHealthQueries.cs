using BuildingBlocks.RateLimiting;

namespace TaxVision.Connectors.Application.Platform;

/// <summary>
/// Conteos crudos por oficina (buzones no desconectados). <c>Active</c> = Connected o Active; <c>RefreshFailed</c> =
/// grant OAuth caducado tras agotar los reintentos; <c>WatchExpired</c> = suscripción push vencida.
/// </summary>
public sealed record MailboxHealthCounts(
    Guid TenantId,
    int Mailboxes,
    int Active,
    int Errored,
    int RefreshFailed,
    int WatchExpired,
    int WatchFailed
);

public sealed record MailboxHealthTenantRow(
    Guid TenantId,
    int Mailboxes,
    int Active,
    int Errored,
    int RefreshFailed,
    int WatchExpired,
    int WatchFailed,
    bool SyncPausedForMissingModule
);

public sealed record MailboxHealthTotals(
    int Tenants,
    int Mailboxes,
    int Errored,
    int RefreshFailed,
    int WatchExpired,
    int WatchFailed,
    int TenantsPausedForMissingModule
);

/// <summary>Salud de buzones de todas las oficinas. Solo metadatos: sin direcciones, nombres ni tokens.</summary>
public sealed record MailboxHealthResponse(
    MailboxHealthTotals Totals,
    IReadOnlyList<MailboxHealthTenantRow> Tenants,
    DateTime GeneratedAtUtc
);

/// <summary>Un buzón de la oficina, por id. Estados como texto.</summary>
public sealed record TenantMailboxHealthItem(
    Guid AccountId,
    string Provider,
    string Status,
    bool IsOffice,
    string? OAuthStatus,
    string? WatchStatus,
    DateTime? WatchExpiresAtUtc,
    int WatchFailureCount,
    DateTime LastActivityAtUtc
);

public sealed record TenantMailboxHealthResponse(
    Guid TenantId,
    bool SyncPausedForMissingModule,
    IReadOnlyList<TenantMailboxHealthItem> Mailboxes
);

/// <summary>Lectura cross-tenant de la salud de buzones (consulta de plataforma).</summary>
public interface IMailboxHealthReader
{
    Task<IReadOnlyList<MailboxHealthCounts>> CountByTenantAsync(DateTime nowUtc, CancellationToken ct);

    Task<IReadOnlyList<TenantMailboxHealthItem>> ListForTenantAsync(
        Guid tenantId,
        DateTime nowUtc,
        CancellationToken ct
    );
}

public sealed record GetMailboxHealthQuery;

public sealed record GetTenantMailboxHealthQuery(Guid TenantId);

public static class GetMailboxHealthHandler
{
    // Módulo comercial de connectors.* (mismo que MailboxSyncModuleGate).
    internal const string EmailModule = "email";

    public static async Task<MailboxHealthResponse> Handle(
        GetMailboxHealthQuery query,
        IMailboxHealthReader reader,
        ITenantEntitlementModulesReader modules,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var counts = await reader.CountByTenantAsync(now, ct);

        var rows = new List<MailboxHealthTenantRow>(counts.Count);
        foreach (var row in counts)
        {
            // En pausa: tiene buzones vivos pero la oficina no tiene el módulo de correo.
            var paused = row.Active > 0 && !await modules.HasModuleAsync(row.TenantId, EmailModule, ct);
            rows.Add(
                new MailboxHealthTenantRow(
                    row.TenantId,
                    row.Mailboxes,
                    row.Active,
                    row.Errored,
                    row.RefreshFailed,
                    row.WatchExpired,
                    row.WatchFailed,
                    paused
                )
            );
        }

        var totals = new MailboxHealthTotals(
            rows.Count,
            rows.Sum(r => r.Mailboxes),
            rows.Sum(r => r.Errored),
            rows.Sum(r => r.RefreshFailed),
            rows.Sum(r => r.WatchExpired),
            rows.Sum(r => r.WatchFailed),
            rows.Count(r => r.SyncPausedForMissingModule)
        );

        var ordered = rows.OrderByDescending(r => r.Errored + r.RefreshFailed + r.WatchExpired + r.WatchFailed)
            .ThenByDescending(r => r.SyncPausedForMissingModule)
            .ToList();
        return new MailboxHealthResponse(totals, ordered, now);
    }

    public static async Task<TenantMailboxHealthResponse> Handle(
        GetTenantMailboxHealthQuery query,
        IMailboxHealthReader reader,
        ITenantEntitlementModulesReader modules,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var mailboxes = await reader.ListForTenantAsync(query.TenantId, now, ct);
        var paused = !await modules.HasModuleAsync(query.TenantId, EmailModule, ct);
        return new TenantMailboxHealthResponse(query.TenantId, paused, mailboxes);
    }
}

using BuildingBlocks.Quotas;
using Microsoft.EntityFrameworkCore;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Infrastructure.Persistence;

namespace TaxVision.Connectors.Infrastructure.Accounts;

/// <summary>
/// Foto de todas las oficinas para la conciliación diaria (job sin oficina: sin filtro de tenant). Dos lecturas sin
/// seguimiento: los buzones no desconectados y las unidades vivas de la clave de buzones.
/// </summary>
internal sealed class EfMailboxCapacityTallies(ConnectorsDbContext db) : IMailboxCapacityTallies
{
    public async Task<IReadOnlyList<MailboxCapacityTally>> ListAsync(CancellationToken ct)
    {
        var accounts = await db
            .TenantEmailAccounts.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(a => a.Status != TenantEmailAccountStatus.Disconnected)
            .Select(a => new { a.TenantId, a.Id })
            .ToListAsync(ct);
        var units = await db.Set<QuotaReservation>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r =>
                r.Key == MailboxCapacity.Key
                && (r.Status == QuotaReservationStatus.Reserved || r.Status == QuotaReservationStatus.Committed)
            )
            .Select(r => new
            {
                r.TenantId,
                r.OperationId,
                r.Status,
            })
            .ToListAsync(ct);

        var tenants = accounts.Select(a => a.TenantId).Concat(units.Select(u => u.TenantId)).Distinct();
        return
        [
            .. tenants.Select(tenant => new MailboxCapacityTally(
                tenant,
                [.. accounts.Where(a => a.TenantId == tenant).Select(a => a.Id)],
                [
                    .. units
                        .Where(u => u.TenantId == tenant)
                        .Select(u => new MailboxLiveUnit(AccountOf(u.OperationId), u.OperationId, u.Status)),
                ]
            )),
        ];
    }

    // La operación es el id del buzón o "id:n" en las reconexiones.
    private static Guid AccountOf(string operationId) =>
        Guid.TryParse(operationId.Split(':')[0], out var accountId) ? accountId : Guid.Empty;
}

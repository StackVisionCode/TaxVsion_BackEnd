using BuildingBlocks.Quotas;
using Microsoft.EntityFrameworkCore;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Infrastructure.Persistence;

namespace TaxVision.Connectors.Infrastructure.Accounts;

/// <summary>Lee las unidades de un buzón en la tabla del libro (por clave primaria: oficina, clave y operación).</summary>
internal sealed class EfMailboxCapacityUnits(ConnectorsDbContext db) : IMailboxCapacityUnits
{
    public async Task<MailboxUnitHistory> GetAsync(Guid tenantId, Guid accountId, CancellationToken ct)
    {
        var first = accountId.ToString("D");
        var next = first + ":";
        var units = await db.Set<QuotaReservation>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r =>
                r.TenantId == tenantId
                && r.Key == MailboxCapacity.Key
                && (r.OperationId == first || r.OperationId.StartsWith(next))
            )
            .Select(r => new { r.OperationId, r.Status })
            .ToListAsync(ct);

        var live = units.Find(u => u.Status is QuotaReservationStatus.Reserved or QuotaReservationStatus.Committed);
        return new MailboxUnitHistory(live?.OperationId, live?.Status, units.Count);
    }
}

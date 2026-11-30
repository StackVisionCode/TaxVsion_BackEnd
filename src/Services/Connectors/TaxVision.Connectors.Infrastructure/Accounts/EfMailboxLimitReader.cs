using BuildingBlocks.Entitlements;
using Microsoft.EntityFrameworkCore;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Infrastructure.Persistence;

namespace TaxVision.Connectors.Infrastructure.Accounts;

/// <summary>
/// Tope de buzones de la proyección local de la foto, leído fresco (sin caché). Sin proyección o sin la clave rige el
/// valor de plataforma, que es ilimitado; un valor que no se entiende tampoco pone tope.
/// </summary>
internal sealed class EfMailboxLimitReader(ConnectorsDbContext db) : IMailboxLimitReader
{
    public async Task<long?> GetLimitAsync(Guid tenantId, CancellationToken ct)
    {
        var json = await db
            .TenantPlanCodeProjections.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.TenantId == tenantId)
            .Select(p => p.EntitlementValuesJson)
            .FirstOrDefaultAsync(ct);
        if (json is null)
            return null;

        var values = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        if (values is null || !values.TryGetValue(MailboxCapacity.Key, out var raw))
            return null;

        var value = EntitlementValue.Parse(raw);
        return value is { IsSuccess: true, Value: { State: EntitlementValueState.Limited, Limit: { } limit } }
            ? limit
            : null;
    }
}

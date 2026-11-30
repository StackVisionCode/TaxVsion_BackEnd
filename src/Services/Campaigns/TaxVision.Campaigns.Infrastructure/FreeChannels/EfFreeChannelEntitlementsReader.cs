using Microsoft.EntityFrameworkCore;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Infrastructure.Persistence;

namespace TaxVision.Campaigns.Infrastructure.FreeChannels;

/// <summary>
/// Valores de Push e In-App de la proyección local de la foto de derechos, leída fresca (sin caché: un límite viejo
/// dejaría pasar o frenaría de más). Sin proyección, los de plataforma.
/// </summary>
internal sealed class EfFreeChannelEntitlementsReader(CampaignsDbContext db) : IFreeChannelEntitlementsReader
{
    public async Task<FreeChannelEntitlements> GetAsync(Guid tenantId, CancellationToken ct)
    {
        var projection = await db
            .TenantPlanCodeProjections.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.TenantId == tenantId)
            .Select(p => new { p.EntitlementValuesJson, p.CurrentPeriodStartUtc })
            .FirstOrDefaultAsync(ct);
        if (projection is null)
            return FreeChannelEntitlements.Platform;

        var values = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
            projection.EntitlementValuesJson
        );
        return FreeChannelEntitlements.Resolve(values, projection.CurrentPeriodStartUtc);
    }
}

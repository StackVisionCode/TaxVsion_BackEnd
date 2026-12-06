using Microsoft.EntityFrameworkCore;
using TaxVision.Campaigns.Application.ChannelControl.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Infrastructure.Persistence.Repositories;

public sealed class CampaignChannelControlRepository(CampaignsDbContext db) : ICampaignChannelControlRepository
{
    // La consulta de plataforma muestra las últimas transiciones; el historial completo queda en la tabla.
    private const int HistoryShown = 100;

    // IgnoreQueryFilters(): el tenant llega explícito (también el de otra oficina en la consulta de plataforma).
    public Task<CampaignChannelControl?> GetAsync(Guid tenantId, CampaignChannel channel, CancellationToken ct) =>
        db
            .CampaignChannelControls.IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.TenantId == tenantId && c.Channel == channel, ct);

    public Task<CampaignChannelControl?> GetWithHistoryAsync(
        Guid tenantId,
        CampaignChannel channel,
        CancellationToken ct
    ) =>
        db
            .CampaignChannelControls.IgnoreQueryFilters()
            .Include(c => c.History.OrderByDescending(h => h.AtUtc).Take(HistoryShown))
            .FirstOrDefaultAsync(c => c.TenantId == tenantId && c.Channel == channel, ct);

    public async Task<IReadOnlyList<CampaignChannelControl>> ListAsync(Guid tenantId, CancellationToken ct) =>
        await db
            .CampaignChannelControls.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId)
            .ToListAsync(ct);

    // Cross-tenant a propósito: la consulta de plataforma lista todas las oficinas.
    public async Task<IReadOnlyList<CampaignChannelControl>> ListRestrictedAsync(CancellationToken ct) =>
        await db
            .CampaignChannelControls.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c =>
                c.State == CampaignChannelState.TemporarilyThrottled
                || c.State == CampaignChannelState.SuspendedForAbuse
                || c.State == CampaignChannelState.AdministrativelyDisabled
            )
            .ToListAsync(ct);

    public async Task AddAsync(CampaignChannelControl control, CancellationToken ct) =>
        await db.CampaignChannelControls.AddAsync(control, ct);
}

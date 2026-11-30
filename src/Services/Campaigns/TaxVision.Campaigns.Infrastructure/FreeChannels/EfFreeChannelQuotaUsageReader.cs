using BuildingBlocks.Quotas;
using Microsoft.EntityFrameworkCore;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Infrastructure.Persistence;

namespace TaxVision.Campaigns.Infrastructure.FreeChannels;

/// <summary>Consultas agregadas sobre <c>QuotaReservations</c> y <c>QuotaCounters</c> de la base de Campaigns.</summary>
public sealed class EfFreeChannelQuotaUsageReader(CampaignsDbContext db) : IFreeChannelQuotaUsageReader
{
    private static readonly string[] Keys =
    [
        FreeChannelEntitlementKeys.PushRecipientsPerPeriod,
        FreeChannelEntitlementKeys.InAppRecipientsPerPeriod,
    ];

    public async Task<IReadOnlyList<Guid>> ListTenantsWithExpiredReservationsAsync(
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        await db.Set<QuotaReservation>()
            .AsNoTracking()
            .Where(r =>
                Keys.Contains(r.Key)
                && r.Status == QuotaReservationStatus.Reserved
                && r.ExpiresAtUtc != null
                && r.ExpiresAtUtc <= nowUtc
            )
            .Select(r => r.TenantId)
            .Distinct()
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> ListTenantsWithUsageSinceAsync(DateTime sinceUtc, CancellationToken ct) =>
        await db.Set<QuotaCounter>()
            .AsNoTracking()
            .Where(c => Keys.Contains(c.Key) && c.UpdatedAtUtc >= sinceUtc)
            .Select(c => c.TenantId)
            .Distinct()
            .ToListAsync(ct);
}

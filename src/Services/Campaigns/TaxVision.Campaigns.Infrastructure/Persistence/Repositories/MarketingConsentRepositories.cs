using Microsoft.EntityFrameworkCore;
using TaxVision.Campaigns.Application.Consent.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;

namespace TaxVision.Campaigns.Infrastructure.Persistence.Repositories;

public sealed class MarketingConsentRepository(CampaignsDbContext db) : IMarketingConsentRepository
{
    public Task AddRangeAsync(IEnumerable<MarketingConsent> consents, CancellationToken ct) =>
        db.MarketingConsents.AddRangeAsync(consents, ct);

    public async Task<IReadOnlySet<string>> ListProvenDestinationsAsync(
        Guid tenantId,
        CampaignChannel channel,
        IReadOnlyCollection<string> destinations,
        CancellationToken ct
    )
    {
        var proven = new HashSet<string>(StringComparer.Ordinal);
        // Por tandas para no pasar el tope de parámetros de SQL Server.
        foreach (var chunk in destinations.Distinct(StringComparer.Ordinal).Chunk(1000))
            proven.UnionWith(
                await db
                    .MarketingConsents.AsNoTracking()
                    .Where(c => c.TenantId == tenantId && c.Channel == channel && chunk.Contains(c.Destination))
                    .Select(c => c.Destination)
                    .Distinct()
                    .ToListAsync(ct)
            );
        return proven;
    }

    public async Task<IReadOnlySet<string>> ListSmsOptedOutDestinationsAsync(
        Guid tenantId,
        IReadOnlyCollection<string> phones,
        CancellationToken ct
    )
    {
        var optedOut = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in phones.Distinct(StringComparer.Ordinal).Chunk(1000))
        {
            var rows = await db
                .Contacts.IgnoreQueryFilters()
                .AsNoTracking()
                .Where(c => c.TenantId == tenantId && c.PhoneE164 != null && chunk.Contains(c.PhoneE164))
                .Select(c => new { c.PhoneE164, c.OptedOutChannels })
                .ToListAsync(ct);
            // El filtro del canal va en memoria: son pocas filas por tanda.
            optedOut.UnionWith(
                rows.Where(r => r.OptedOutChannels.HasFlag(CampaignChannel.Sms)).Select(r => r.PhoneE164!)
            );
        }
        return optedOut;
    }

    public async Task<IReadOnlyList<MarketingConsent>> ListForContactAsync(
        Guid tenantId,
        Guid contactId,
        CancellationToken ct
    ) =>
        await db
            .MarketingConsents.AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.ContactId == contactId)
            .OrderByDescending(c => c.CapturedAtUtc)
            .ToListAsync(ct);
}

public sealed class MarketingConsentPolicyRepository(CampaignsDbContext db) : IMarketingConsentPolicyRepository
{
    public Task<MarketingConsentPolicy?> GetAsync(CancellationToken ct) =>
        db.MarketingConsentPolicies.FirstOrDefaultAsync(p => p.Id == MarketingConsentPolicy.GlobalId, ct);

    public async Task<MarketingConsentRules> GetRulesAsync(CancellationToken ct) =>
        (
            await db
                .MarketingConsentPolicies.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == MarketingConsentPolicy.GlobalId, ct)
        )?.Rules
        ?? MarketingConsentRules.Default;

    public async Task<IReadOnlyList<MarketingConsentPolicyChange>> ListChangesAsync(int take, CancellationToken ct) =>
        await db
            .MarketingConsentPolicyChanges.AsNoTracking()
            .OrderByDescending(c => c.AtUtc)
            .Take(take)
            .ToListAsync(ct);

    public async Task AddAsync(MarketingConsentPolicy policy, CancellationToken ct) =>
        await db.MarketingConsentPolicies.AddAsync(policy, ct);
}

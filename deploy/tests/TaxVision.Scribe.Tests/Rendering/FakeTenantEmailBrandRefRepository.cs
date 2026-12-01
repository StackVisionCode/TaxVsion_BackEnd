using TaxVision.Scribe.Application.Abstractions;
using TaxVision.Scribe.Domain.Projections;

namespace TaxVision.Scribe.Tests.Rendering;

internal sealed class FakeTenantEmailBrandRefRepository : ITenantEmailBrandRefRepository
{
    public Dictionary<Guid, TenantEmailBrandRef> Rows { get; } = [];
    public int Reads { get; private set; }

    public void Seed(
        Guid tenantId,
        string? primaryColor = null,
        string? accentColor = null,
        string headerStyle = "LogoAndName",
        bool showPhone = false,
        bool showEmail = false,
        bool showWebsite = false,
        bool showBookingLink = false,
        bool showAddress = true,
        string? signatureLine = null,
        string? footerNote = null
    )
    {
        var row = TenantEmailBrandRef.Create(tenantId);
        row.Apply(
            new TenantEmailBrandValues(
                1,
                primaryColor,
                accentColor,
                headerStyle,
                showPhone,
                showEmail,
                showWebsite,
                showBookingLink,
                showAddress,
                signatureLine,
                footerNote
            ),
            DateTime.UtcNow
        );
        Rows[tenantId] = row;
    }

    public Task<TenantEmailBrandRef?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default)
    {
        Reads++;
        return Task.FromResult(Rows.GetValueOrDefault(tenantId));
    }

    public Task AddAsync(TenantEmailBrandRef row, CancellationToken ct = default)
    {
        Rows[row.TenantId] = row;
        return Task.CompletedTask;
    }
}

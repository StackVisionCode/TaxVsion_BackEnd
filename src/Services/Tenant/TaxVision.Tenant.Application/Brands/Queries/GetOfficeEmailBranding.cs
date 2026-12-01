using TaxVision.Tenant.Application.Brands.Abstractions;
using TaxVision.Tenant.Domain.Brands;

namespace TaxVision.Tenant.Application.Brands.Queries;

public sealed record GetOfficeEmailBrandingQuery(Guid TenantId);

/// <summary>Sin marca guardada devuelve los valores por defecto con versión 0.</summary>
public static class GetOfficeEmailBrandingHandler
{
    public static async Task<OfficeEmailBrandingResponse> Handle(
        GetOfficeEmailBrandingQuery query,
        IOfficeEmailBrandingRepository brandings,
        CancellationToken ct
    ) =>
        OfficeEmailBrandingResponse.From(
            await brandings.GetAsync(query.TenantId, ct) ?? OfficeEmailBranding.CreateDefault(query.TenantId)
        );
}

using TaxVision.Tenant.Domain.Brands;

namespace TaxVision.Tenant.Application.Brands.Abstractions;

/// <summary>Marca de correo de la oficina (una fila por oficina, tenantId explícito).</summary>
public interface IOfficeEmailBrandingRepository
{
    Task<OfficeEmailBranding?> GetAsync(Guid tenantId, CancellationToken ct);

    Task AddAsync(OfficeEmailBranding branding, CancellationToken ct);
}

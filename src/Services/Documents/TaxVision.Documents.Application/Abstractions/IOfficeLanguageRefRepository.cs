using TaxVision.Documents.Domain.Offices;

namespace TaxVision.Documents.Application.Abstractions;

/// <summary>Proyección local del idioma de la oficina (fuente de verdad: perfil de Tenant).</summary>
public interface IOfficeLanguageRefRepository
{
    Task<OfficeLanguageRef?> GetAsync(Guid tenantId, CancellationToken ct = default);

    Task AddAsync(OfficeLanguageRef language, CancellationToken ct = default);
}

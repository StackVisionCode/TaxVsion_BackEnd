using TaxVision.Campaigns.Domain.Offices;

namespace TaxVision.Campaigns.Application.Unsubscribes;

/// <summary>Datos del pie del correo de campañas por oficina (MAIL-02).</summary>
public interface IOfficeFooterRefRepository
{
    Task<OfficeFooterRef?> GetAsync(Guid tenantId, CancellationToken ct);

    Task AddAsync(OfficeFooterRef row, CancellationToken ct);
}

using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Application.Access;

/// <summary>Proyección del derecho a la app por oficina; tenant siempre explícito.</summary>
public interface IMobileAppAccessRepository
{
    Task<MobileAppAccess?> GetAsync(Guid tenantId, CancellationToken ct);

    Task AddAsync(MobileAppAccess access, CancellationToken ct);
}

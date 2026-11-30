using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Application.Access.Policy;

/// <summary>La única fila de la política de acceso a la app y su historial.</summary>
public interface IMobileAppAccessPolicyRepository
{
    /// <summary>La política para cambiarla. Null si nunca se cambió (rige <c>Enforce</c>).</summary>
    Task<MobileAppAccessPolicy?> GetAsync(CancellationToken ct);

    /// <summary>Solo el modo vigente, sin seguimiento (lectura de la caché).</summary>
    Task<MobileAppAccessMode?> GetModeAsync(CancellationToken ct);

    /// <summary>Últimos cambios, lo más nuevo primero.</summary>
    Task<IReadOnlyList<MobileAppAccessPolicyChange>> ListChangesAsync(int take, CancellationToken ct);

    Task AddAsync(MobileAppAccessPolicy policy, CancellationToken ct);
}

using TaxVision.Auth.Domain.ApplicationAccess;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>La única fila del interruptor del acceso por aplicación y su historial.</summary>
public interface IPlatformApplicationAccessPolicyRepository
{
    /// <summary>La política para cambiarla. Null si nunca se cambió (rige <c>Enforce</c>).</summary>
    Task<PlatformApplicationAccessPolicy?> GetAsync(CancellationToken ct = default);

    /// <summary>Solo el modo vigente, sin seguimiento (lectura de la caché).</summary>
    Task<ApplicationAccessMode?> GetModeAsync(CancellationToken ct = default);

    /// <summary>Inv. 08 F4: modo del cupo de clientes con acceso, sin seguimiento. Null si nunca se cambió (Enforce).</summary>
    Task<ApplicationAccessMode?> GetPortalAccountLimitModeAsync(CancellationToken ct = default);

    /// <summary>Últimos cambios, lo más nuevo primero.</summary>
    Task<IReadOnlyList<PlatformApplicationAccessPolicyChange>> ListChangesAsync(
        int take,
        CancellationToken ct = default
    );

    Task AddAsync(PlatformApplicationAccessPolicy policy, CancellationToken ct = default);
}

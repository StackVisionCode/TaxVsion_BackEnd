using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>La única fila del modo de autorización de plataforma y su historial.</summary>
public interface IPlatformAuthorizationPolicyRepository
{
    /// <summary>Para cambiarla. Null si la migración inicial aún no corrió.</summary>
    Task<PlatformAuthorizationPolicy?> GetAsync(CancellationToken ct);

    Task<PlatformAuthorizationPolicy?> GetReadOnlyAsync(CancellationToken ct);

    /// <summary>Últimos cambios, lo más nuevo primero.</summary>
    Task<IReadOnlyList<PlatformAuthorizationPolicyChange>> ListChangesAsync(int take, CancellationToken ct);

    Task AddAsync(PlatformAuthorizationPolicy policy, CancellationToken ct);
}

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Quién tiene el rol de sistema Platform Owner en la oficina de plataforma.</summary>
public interface IPlatformOwners
{
    Task<bool> IsOwnerAsync(Guid userId, CancellationToken ct);

    /// <summary>Owners con la cuenta activa.</summary>
    Task<int> CountActiveAsync(CancellationToken ct);

    Task<IReadOnlyList<Guid>> GetActiveIdsAsync(CancellationToken ct);
}

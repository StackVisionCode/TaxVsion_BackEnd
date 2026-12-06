using TaxVision.Auth.Application.Abstractions;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Oficina sin Owners de plataforma: la guardia del Owner nunca interviene.</summary>
internal sealed class NoPlatformOwners : IPlatformOwners
{
    public static readonly NoPlatformOwners Instance = new();

    public Task<bool> IsOwnerAsync(Guid userId, CancellationToken ct) => Task.FromResult(false);

    public Task<int> CountActiveAsync(CancellationToken ct) => Task.FromResult(0);

    public Task<IReadOnlyList<Guid>> GetActiveIdsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Guid>>([]);
}

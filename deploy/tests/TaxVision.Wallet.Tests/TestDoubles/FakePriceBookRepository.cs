using TaxVision.Wallet.Application.Pricing;
using TaxVision.Wallet.Domain.Pricing;

namespace TaxVision.Wallet.Tests.TestDoubles;

/// <summary>Catálogo en memoria con una versión vigente (SMS a 10_000 micros por defecto).</summary>
public sealed class FakePriceBookRepository : IPriceBookRepository
{
    public PriceBookVersion? Active { get; set; } =
        PriceBookVersion
            .Publish(1, new Dictionary<PriceChannel, long> { [PriceChannel.Sms] = 10_000 }, Guid.NewGuid())
            .Value;

    public Task<PriceBookVersion?> GetActiveVersionAsync(CancellationToken ct = default) => Task.FromResult(Active);

    /// <summary>Mayor versión publicada; null = la de la vigente.</summary>
    public int? MaxVersion { get; set; }

    public Task<int> GetMaxVersionAsync(CancellationToken ct = default) =>
        Task.FromResult(MaxVersion ?? Active?.Version ?? 0);

    /// <summary>Historial que devuelve <see cref="ListVersionsAsync"/>; vacío = solo la vigente.</summary>
    public List<PriceBookVersion> History { get; } = [];

    public Task<IReadOnlyList<PriceBookVersion>> ListVersionsAsync(int take, CancellationToken ct = default)
    {
        IReadOnlyList<PriceBookVersion> all =
            History.Count > 0 ? History
            : Active is null ? []
            : [Active];
        return Task.FromResult<IReadOnlyList<PriceBookVersion>>(
            all.OrderByDescending(v => v.Version).Take(take).ToList()
        );
    }

    /// <summary>Oficinas con monedero.</summary>
    public List<Guid> Offices { get; } = [];

    public Task<IReadOnlyList<Guid>> ListOfficesWithWalletAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Guid>>(Offices);

    public Task AddVersionAsync(PriceBookVersion version, CancellationToken ct = default)
    {
        Active = version;
        return Task.CompletedTask;
    }
}

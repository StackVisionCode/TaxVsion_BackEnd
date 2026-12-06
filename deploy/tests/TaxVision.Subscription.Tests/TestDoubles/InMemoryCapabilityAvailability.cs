using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Catalog;

namespace TaxVision.Subscription.Tests.TestDoubles;

/// <summary>Interruptor de capacidades en memoria.</summary>
public sealed class InMemoryCapabilityAvailability : ICapabilityAvailabilityRepository
{
    public List<CapabilityAvailability> Stored { get; } = [];

    public static InMemoryCapabilityAvailability WithPaused(params string[] keys)
    {
        var store = new InMemoryCapabilityAvailability();
        foreach (var key in keys)
            store.Stored.Add(CapabilityAvailability.PauseNew(key, "Not finished", Guid.Empty, DateTime.UtcNow).Value);
        return store;
    }

    public Task<CapabilityAvailability?> GetByKeyForUpdateAsync(string key, CancellationToken ct = default) =>
        Task.FromResult(Stored.FirstOrDefault(capability => capability.Key == key));

    public Task<IReadOnlyList<CapabilityAvailability>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CapabilityAvailability>>([.. Stored.OrderBy(capability => capability.Key)]);

    public Task<IReadOnlySet<string>> GetPausedKeysAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlySet<string>>(
            Stored.Where(capability => capability.IsPaused).Select(capability => capability.Key).ToHashSet()
        );

    public Task AddAsync(CapabilityAvailability capability, CancellationToken ct = default)
    {
        Stored.Add(capability);
        return Task.CompletedTask;
    }
}

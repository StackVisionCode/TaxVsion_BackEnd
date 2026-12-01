using BuildingBlocks.RateLimiting;

namespace TaxVision.Postmaster.Tests.Consumers;

/// <summary>Proyección de módulos en memoria. <see cref="Answers"/> se consume en orden; vacía = sin proyección.</summary>
internal sealed class FakeModulesReader : ITenantEntitlementModulesReader
{
    public Queue<IReadOnlyList<string>?> Answers { get; } = new();
    public IReadOnlyList<string>? Default { get; set; }
    public int Calls { get; private set; }

    public Task<IReadOnlyList<string>?> GetEnabledModulesAsync(Guid tenantId, CancellationToken ct = default)
    {
        Calls++;
        return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : Default);
    }
}

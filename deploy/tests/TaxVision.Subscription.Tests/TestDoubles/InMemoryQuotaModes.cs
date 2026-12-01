using TaxVision.Subscription.Application.Quotas;
using TaxVision.Subscription.Domain.Quotas;

namespace TaxVision.Subscription.Tests.TestDoubles;

/// <summary>Proyección del modo de los cupos en memoria.</summary>
public sealed class InMemoryQuotaModes : IQuotaEnforcementModeRepository
{
    public List<QuotaEnforcementModeProjection> Rows { get; } = [];

    /// <summary>Fija el modo de una clave como si lo hubiera publicado su servicio.</summary>
    public InMemoryQuotaModes With(string key, QuotaEnforcementState mode)
    {
        Rows.RemoveAll(row => row.Key == key);
        Rows.Add(QuotaEnforcementModeProjection.Create(key, "Test", mode, DateTime.UtcNow, DateTime.UtcNow).Value);
        return this;
    }

    public Task<QuotaEnforcementModeProjection?> GetForUpdateAsync(string key, CancellationToken ct = default) =>
        Task.FromResult(Rows.FirstOrDefault(row => row.Key == key));

    public Task<IReadOnlyList<QuotaEnforcementModeProjection>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<QuotaEnforcementModeProjection>>(Rows.ToList());

    public Task AddAsync(QuotaEnforcementModeProjection projection, CancellationToken ct = default)
    {
        Rows.Add(projection);
        return Task.CompletedTask;
    }
}

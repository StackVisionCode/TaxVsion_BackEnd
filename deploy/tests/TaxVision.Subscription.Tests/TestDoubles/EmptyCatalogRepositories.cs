using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;

namespace TaxVision.Subscription.Tests.TestDoubles;

/// <summary>Catálogo de módulos fijo (vacío por defecto: la revisión de requisitos no cancela nada sin catálogo).</summary>
internal sealed class FixedModuleRepository(params Module[] modules) : IModuleRepository
{
    public Task<IReadOnlyList<Module>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Module>>(modules);

    public Task<Module?> GetByCodeAsync(string code, CancellationToken ct = default) =>
        Task.FromResult(modules.FirstOrDefault(module => module.Code == code));

    public Task<Module?> GetByCodeForUpdateAsync(string code, CancellationToken ct = default) =>
        GetByCodeAsync(code, ct);

    public Task AddAsync(Module module, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>Oficina sin excepciones de entitlements.</summary>
internal sealed class NoEntitlementOverrides : ITenantEntitlementOverrideRepository
{
    public Task<IReadOnlyList<TenantEntitlementOverride>> GetByTenantIdAsync(
        Guid tenantId,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<TenantEntitlementOverride>>([]);

    public Task<TenantEntitlementOverride?> GetForUpdateAsync(
        Guid tenantId,
        string key,
        CancellationToken ct = default
    ) => Task.FromResult<TenantEntitlementOverride?>(null);

    public Task AddAsync(TenantEntitlementOverride item, CancellationToken ct = default) => Task.CompletedTask;

    public void Remove(TenantEntitlementOverride item) { }

    public Task<IReadOnlyList<TenantEntitlementOverride>> ListExpiryPendingAsync(
        DateTime nowUtc,
        int take,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<TenantEntitlementOverride>>([]);
}

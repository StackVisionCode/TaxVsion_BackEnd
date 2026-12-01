using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.ApplicationAccess.PortalAccounts;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.ApplicationAccess;
using TaxVision.Auth.Domain.Sessions;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Conteos de cuentas e invitaciones de portal fijos; lo demás no participa.</summary>
internal sealed class FixedPortalAccountCounts(int active = 0, int pending = 0) : IApplicationAccessQueries
{
    public int Active { get; set; } = active;
    public int Pending { get; set; } = pending;

    public Task<int> CountActivePortalAccountsAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(Active);

    public Task<int> CountPendingPortalInvitationsAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(Pending);

    public Task<IReadOnlyList<UserSession>> GetActiveSessionsAsync(
        Guid tenantId,
        ApplicationSessionScope scope,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<UserSession>>([]);

    public Task<int> CountActiveSessionsAsync(
        Guid tenantId,
        ApplicationSessionScope scope,
        CancellationToken ct = default
    ) => Task.FromResult(0);

    public Task<IReadOnlyList<Guid>> FindTenantsWithExpiredMobileGraceAsync(
        DateTime lostBeforeUtc,
        int take,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<Guid>>([]);
}

/// <summary>Interruptor del acceso por aplicación en memoria (sin fila = valores por defecto).</summary>
internal sealed class InMemoryApplicationAccessPolicies : IPlatformApplicationAccessPolicyRepository
{
    public List<PlatformApplicationAccessPolicy> Policies { get; } = [];

    public Task<PlatformApplicationAccessPolicy?> GetAsync(CancellationToken ct = default) =>
        Task.FromResult(Policies.FirstOrDefault());

    public Task<ApplicationAccessMode?> GetModeAsync(CancellationToken ct = default) =>
        Task.FromResult(Policies.FirstOrDefault()?.Mode);

    public Task<ApplicationAccessMode?> GetPortalAccountLimitModeAsync(CancellationToken ct = default) =>
        Task.FromResult(Policies.FirstOrDefault()?.PortalAccountLimitMode);

    public Task<IReadOnlyList<PlatformApplicationAccessPolicyChange>> ListChangesAsync(
        int take,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlyList<PlatformApplicationAccessPolicyChange>>(
            Policies.SelectMany(p => p.Changes).OrderByDescending(c => c.AtUtc).Take(take).ToList()
        );

    public Task AddAsync(PlatformApplicationAccessPolicy policy, CancellationToken ct = default)
    {
        Policies.Add(policy);
        return Task.CompletedTask;
    }

    /// <summary>Política guardada con este modo del cupo de clientes con acceso.</summary>
    public InMemoryApplicationAccessPolicies WithPortalLimitMode(ApplicationAccessMode mode)
    {
        var policy = PlatformApplicationAccessPolicy.CreateDefault(DateTime.UtcNow);
        if (mode != ApplicationAccessMode.Enforce)
            policy.ChangePortalAccountLimitMode(mode, "Test", Guid.NewGuid(), DateTime.UtcNow);
        Policies.Add(policy);
        return this;
    }
}

/// <summary>Arma la guardia del cupo de clientes con acceso sobre dobles en memoria.</summary>
internal static class PortalAccountsTestKit
{
    /// <summary>Sin proyección del cupo: nunca topa (para las pruebas que no tratan del cupo).</summary>
    public static PortalAccountLimitGuard Open() => Guard();

    public static PortalAccountLimitGuard Guard(
        ITenantPlanLimitsStore? limits = null,
        FixedPortalAccountCounts? counts = null,
        ApplicationAccessMode mode = ApplicationAccessMode.Enforce,
        IAuthAuditWriter? audit = null
    ) =>
        new(
            limits ?? new InMemoryPlanLimitsStore(),
            counts ?? new FixedPortalAccountCounts(),
            new InMemoryApplicationAccessPolicies().WithPortalLimitMode(mode),
            new AuthAuditTrail(
                audit ?? new FakeAuthAuditWriter(),
                new FakeRequestContext(),
                new FakeCorrelationContext()
            )
        );
}

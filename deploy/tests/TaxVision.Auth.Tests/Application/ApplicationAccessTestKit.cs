using BuildingBlocks.Common;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Domain.ApplicationAccess;
using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Proyección de límites en memoria, varias oficinas.</summary>
internal sealed class InMemoryPlanLimitsStore : ITenantPlanLimitsStore
{
    public Dictionary<Guid, TenantPlanLimits> Items { get; } = [];

    public Task<TenantPlanLimits?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(Items.GetValueOrDefault(tenantId));

    public Task AddAsync(TenantPlanLimits limits, CancellationToken ct = default)
    {
        Items[limits.Id] = limits;
        return Task.CompletedTask;
    }

    /// <summary>Fija las tres claves; un false pierde el acceso en <paramref name="lostAtUtc"/> (o ahora).</summary>
    public TenantPlanLimits Set(
        Guid tenantId,
        bool? clientPortal = null,
        bool? clientMobile = null,
        bool? crmMobile = null,
        DateTime? lostAtUtc = null
    )
    {
        var limits = TenantPlanLimits.Create(tenantId, "PRO", 10, 5, 0, "[]");
        limits.ApplyApplicationAccess(clientPortal, clientMobile, crmMobile, lostAtUtc ?? DateTime.UtcNow);
        Items[tenantId] = limits;
        return limits;
    }
}

/// <summary>Modo fijo del interruptor, sin base.</summary>
internal sealed class FixedApplicationAccessMode(ApplicationAccessMode mode) : IApplicationAccessModeReader
{
    public ApplicationAccessMode Mode { get; set; } = mode;

    public Task<ApplicationAccessMode> GetAsync(CancellationToken ct = default) => Task.FromResult(Mode);

    public void Invalidate() { }
}

/// <summary>Arma la puerta del acceso por aplicación sobre dobles en memoria.</summary>
internal static class ApplicationAccessTestKit
{
    /// <summary>Puerta apagada: para las pruebas que no tratan del acceso por aplicación (staff en el canal móvil).</summary>
    public static ApplicationAccessGate Off() => Gate(mode: ApplicationAccessMode.Off);

    public static ApplicationAccessGate Gate(
        ITenantPlanLimitsStore? limits = null,
        ApplicationAccessMode mode = ApplicationAccessMode.Enforce,
        IMfaRepository? mfa = null,
        IAuthAuditWriter? audit = null,
        bool mfaEnforced = false,
        IOperatorAttestationRequirement? attestation = null,
        ClosedTenantExportWindow? exportWindow = null
    ) =>
        new(
            limits ?? new InMemoryPlanLimitsStore(),
            new FixedApplicationAccessMode(mode),
            mfa ?? new InMemoryMfaRepository(),
            Options.Create(new MfaOptions { Enforced = mfaEnforced }),
            new AuthAuditTrail(
                audit ?? new FakeAuthAuditWriter(),
                new FakeRequestContext(),
                new FakeCorrelationContext()
            ),
            attestation ?? new FixedOperatorAttestation(),
            exportWindow
        );
}

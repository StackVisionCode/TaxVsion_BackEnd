using System.Text.Json;
using BuildingBlocks.Domain;
using BuildingBlocks.RateLimiting;

namespace TaxVision.Tenant.Domain.RateLimiting;

/// <summary>
/// RateLimit Fase 2 — proyección local de "¿qué PlanCode tiene este tenant hoy?", mismo patrón
/// que la copia original de Customer (Fase 6) y que <c>UserPermissionsProjection</c> (RBAC Fase 7)
/// dentro de este mismo servicio. Implementa <see cref="ITenantPlanCodeProjection"/> para que el
/// handler compartido de BuildingBlocks pueda operar sobre ella genéricamente.
/// </summary>
public sealed class TenantPlanCodeProjection : TenantEntity, ITenantPlanCodeProjection
{
    private TenantPlanCodeProjection() { }

    public string PlanCode { get; private set; } = string.Empty;
    public long RevisionNumber { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public string EnabledModulesJson { get; private set; } = "[]";

    public IReadOnlyList<string> EnabledModules => Deserialize(EnabledModulesJson);

    /// <summary>Estado comercial de la suscripción (V2-F5-L03); null hasta el primer aviso que lo trae.</summary>
    public string? SubscriptionStatus { get; private set; }

    /// <summary>Desde cuándo Subscription retiene el cobro de la oficina; null = sin retención.</summary>
    public DateTime? BillingHeldAtUtc { get; private set; }

    /// <summary>
    /// Aplica el estado comercial del aviso solo si es el de la revisión vigente (la que ya aceptó
    /// <see cref="ApplyIfNewer(string, long, IReadOnlyList{string})"/>): uno más viejo no pisa nada y un replay no
    /// cambia nada. Sin dato de retención (publicador viejo) se conserva la que había. Devuelve si cambió algo.
    /// </summary>
    public bool ApplyCommercial(
        long revisionNumber,
        string? subscriptionStatus,
        bool? billingHeld,
        DateTime? billingHeldAtUtc
    )
    {
        if (revisionNumber != RevisionNumber)
            return false;

        var changed = false;
        if (subscriptionStatus is not null && subscriptionStatus != SubscriptionStatus)
        {
            SubscriptionStatus = subscriptionStatus;
            changed = true;
        }

        if (billingHeld is { } held)
        {
            var heldAt = held ? billingHeldAtUtc ?? BillingHeldAtUtc ?? UpdatedAtUtc : (DateTime?)null;
            if (heldAt != BillingHeldAtUtc)
            {
                BillingHeldAtUtc = heldAt;
                changed = true;
            }
        }

        return changed;
    }

    public static TenantPlanCodeProjection Create(Guid tenantId, string planCode, long revisionNumber)
    {
        var projection = new TenantPlanCodeProjection
        {
            Id = Guid.NewGuid(),
            PlanCode = planCode,
            RevisionNumber = revisionNumber,
            UpdatedAtUtc = DateTime.UtcNow,
        };
        projection.SetTenant(tenantId);
        return projection;
    }

    public void ApplyIfNewer(string planCode, long revisionNumber) =>
        ApplyIfNewer(planCode, revisionNumber, EnabledModules);

    /// <summary>
    /// Override del default de <see cref="ITenantPlanCodeProjection"/>: además de plan+revisión,
    /// persiste los módulos habilitados. Idempotente por revisión monotónica.
    /// </summary>
    public void ApplyIfNewer(string planCode, long revisionNumber, IReadOnlyList<string> enabledModules)
    {
        if (revisionNumber < RevisionNumber)
            return;
        PlanCode = planCode;
        RevisionNumber = revisionNumber;
        EnabledModulesJson = Serialize(enabledModules);
        UpdatedAtUtc = DateTime.UtcNow;
    }

    private static string Serialize(IReadOnlyList<string> modules) => JsonSerializer.Serialize(modules);

    private static IReadOnlyList<string> Deserialize(string json) =>
        string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<string>>(json) ?? [];
}

using System.Text.Json;
using BuildingBlocks.Domain;
using BuildingBlocks.Entitlements;
using BuildingBlocks.RateLimiting;

namespace TaxVision.Connectors.Domain.RateLimiting;

/// <summary>
/// RateLimit Fase 2 — proyección local de "¿qué PlanCode tiene este tenant hoy?", mismo patrón
/// que Customer (Fase 6) y Tenant (Fase 2.1), y que <c>UserPermissionsProjection</c> (RBAC Fase 7)
/// dentro de este mismo servicio. Implementa <see cref="ITenantPlanCodeProjection"/> para que el
/// handler compartido de BuildingBlocks pueda operar sobre ella genéricamente.
/// Además persiste los módulos habilitados del plan (<c>EnabledModulesJson</c>) para el gate de módulo Fase 1 (opt-in).
/// </summary>
public sealed class TenantPlanCodeProjection : TenantEntity, ITenantPlanCodeProjection
{
    private TenantPlanCodeProjection() { }

    public string PlanCode { get; private set; } = string.Empty;
    public long RevisionNumber { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Módulos comerciales habilitados por el plan, serializados como JSON.</summary>
    public string EnabledModulesJson { get; private set; } = "[]";

    /// <summary>Claves de la foto cuyo dueño es Connectors (<c>email.*</c>), en JSON.</summary>
    public string EntitlementValuesJson { get; private set; } = "{}";

    public IReadOnlyDictionary<string, string> EntitlementValues =>
        string.IsNullOrWhiteSpace(EntitlementValuesJson)
            ? new Dictionary<string, string>()
            : JsonSerializer.Deserialize<Dictionary<string, string>>(EntitlementValuesJson)
                ?? new Dictionary<string, string>();

    /// <inheritdoc />
    public IReadOnlyList<string> EnabledModules => Deserialize(EnabledModulesJson);

    /// <summary>Guarda las claves de Connectors de la foto; idempotente por revisión monotónica.</summary>
    public void ApplyEntitlementValues(long revisionNumber, IReadOnlyDictionary<string, string> values)
    {
        if (revisionNumber < RevisionNumber)
            return;
        var owned = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
            if (EntitlementKeyRegistry.Find(key)?.OwnerContext == OwnerContext)
                owned[key] = value;
        EntitlementValuesJson = JsonSerializer.Serialize(owned);
    }

    private const string OwnerContext = "Connectors";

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

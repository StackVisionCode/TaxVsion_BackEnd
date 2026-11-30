using System.Text.Json;
using BuildingBlocks.Domain;
using BuildingBlocks.Entitlements;
using BuildingBlocks.RateLimiting;

namespace TaxVision.Campaigns.Domain.RateLimiting;

/// <summary>
/// Proyección local de "¿qué PlanCode tiene este tenant hoy?", mismo patrón que Notes y que
/// <see cref="TaxVision.Campaigns.Domain.Permissions.UserPermissionsProjection"/> (RBAC) dentro de
/// este mismo servicio. Implementa <see cref="ITenantPlanCodeProjection"/> para que el handler
/// compartido de BuildingBlocks pueda operar sobre ella genéricamente.
///
/// <para>Gate de módulo (opt-in): persiste además los módulos habilitados del plan.</para>
/// <para>PB2: guarda también las claves de la foto que Campaigns hace cumplir y el inicio del período.</para>
/// </summary>
public sealed class TenantPlanCodeProjection : TenantEntity, ITenantPlanCodeProjection
{
    private TenantPlanCodeProjection() { }

    public string PlanCode { get; private set; } = string.Empty;
    public long RevisionNumber { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public string EnabledModulesJson { get; private set; } = "[]";

    /// <summary>Claves de la foto cuyo dueño es Campaigns (<c>campaigns.*</c>), en JSON.</summary>
    public string EntitlementValuesJson { get; private set; } = "{}";

    /// <summary>Inicio del período vigente de la suscripción: ancla del mes de las cuotas. Null = mes UTC.</summary>
    public DateTime? CurrentPeriodStartUtc { get; private set; }

    public IReadOnlyDictionary<string, string> EntitlementValues => DeserializeValues(EntitlementValuesJson);

    /// <inheritdoc />
    public IReadOnlyList<string> EnabledModules => Deserialize(EnabledModulesJson);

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

    /// <summary>Guarda las claves de Campaigns de la foto y el ancla; idempotente por revisión monotónica.</summary>
    public void ApplyEntitlementValues(
        long revisionNumber,
        IReadOnlyDictionary<string, string> values,
        DateTime? currentPeriodStartUtc
    )
    {
        if (revisionNumber < RevisionNumber)
            return;
        var owned = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
            if (EntitlementKeyRegistry.Find(key)?.OwnerContext == OwnerContext)
                owned[key] = value;
        EntitlementValuesJson = JsonSerializer.Serialize(owned);
        CurrentPeriodStartUtc = currentPeriodStartUtc;
    }

    private const string OwnerContext = "Campaigns";

    private static string Serialize(IReadOnlyList<string> modules) => JsonSerializer.Serialize(modules);

    private static IReadOnlyDictionary<string, string> DeserializeValues(string json) =>
        string.IsNullOrWhiteSpace(json)
            ? new Dictionary<string, string>()
            : JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>();

    private static IReadOnlyList<string> Deserialize(string json) =>
        string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<string>>(json) ?? [];
}

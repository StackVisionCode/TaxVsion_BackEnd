using BuildingBlocks.Entitlements;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.Entitlements.Queries;

/// <summary>F11 (COM-012): de dónde sale cada valor de una oficina. Solo PlatformAdmin.</summary>
public sealed record GetEffectiveConfigurationQuery(Guid TenantId, PlatformOperatorStamp? Operator = null);

public sealed record EffectiveConfigurationResponse(
    Guid TenantId,
    string PlanCode,
    Guid PlanVersionId,
    int PlanVersionNumber,
    string SubscriptionStatus,
    IReadOnlyList<EffectiveConfigurationEntryResponse> Entries,
    // Cobro retenido por la plataforma (oficina suspendida o cerrada) y la última liberación.
    DateTime? BillingHeldAtUtc = null,
    DateTime? BillingHoldReleasedAtUtc = null,
    // V2-F6-L03: versión (para expectedVersion), período, ciclo, cancelación, cambio pendiente, descuento y migraciones.
    long Version = 0,
    DateTime? CurrentPeriodStartUtc = null,
    DateTime? CurrentPeriodEndUtc = null,
    string? BillingCycle = null,
    bool CancelAtPeriodEnd = false,
    EffectivePendingChangeResponse? PendingChange = null,
    EffectiveDiscountResponse? ActiveDiscount = null,
    IReadOnlyList<EffectiveScheduledMigrationResponse>? ScheduledMigrations = null
);

/// <summary>Cambio de plan en curso: <c>Upgrade</c> esperando el cobro o <c>Downgrade</c> agendado.</summary>
public sealed record EffectivePendingChangeResponse(
    string Kind,
    string ToPlanCode,
    string? ToBillingCycle,
    DateTime RequestedAtUtc,
    DateTime? EffectiveAtUtc
);

/// <summary>Descuento vigente, sin datos del código.</summary>
public sealed record EffectiveDiscountResponse(
    string Source,
    int? PercentBasisPoints,
    long? AmountCents,
    string? Currency,
    string Duration,
    DateTime? EndsAtUtc
);

/// <summary>Migración agendada para la oficina: <c>PlanVersion</c>, <c>AddOnPrice</c> o <c>SeatPrice</c>.</summary>
public sealed record EffectiveScheduledMigrationResponse(
    string Kind,
    Guid? MigrationId,
    Guid? ItemId,
    DateTime? EffectiveAtUtc
);

/// <summary>
/// Una clave por capas: valor de plataforma, de la edición contratada (null = la edición no la define), excepción de
/// la oficina, aporte de cada add-on y valor efectivo (el de la foto). <see cref="Source"/>: <c>Platform</c>,
/// <c>Plan</c>, <c>Override</c> o <c>AddOn</c>.
/// </summary>
public sealed record EffectiveConfigurationEntryResponse(
    string Key,
    string Kind,
    string? Unit,
    string Period,
    string? PlatformDefault,
    string? PlanValue,
    EffectiveOverrideResponse? Override,
    IReadOnlyList<EffectiveAddOnResponse> AddOns,
    string CommercialValue,
    long? TechnicalMax,
    string Source,
    // V2-F6-L03: modo de cumplimiento publicado por su servicio (null = no confirmado).
    string? QuotaMode = null,
    // D-08 (aditivo): nombre, tipo y dueño de la clave; null = clave fuera del registro y del catálogo de módulos.
    EffectiveCapabilityResponse? Capability = null
);

/// <summary>Lo que el registro (o el catálogo de módulos) dice de una clave, para pintarla sin mostrar el código.</summary>
public sealed record EffectiveCapabilityResponse(
    string DataType,
    string OwnerContext,
    EntitlementLabels Labels,
    bool AllowsUnlimited
);

public sealed record EffectiveOverrideResponse(
    string Value,
    string Reason,
    Guid GrantedBy,
    DateTime GrantedAtUtc,
    DateTime? ExpiresAtUtc,
    bool InForce
);

public sealed record EffectiveAddOnResponse(
    string Code,
    string Name,
    int Quantity,
    string Amount,
    string MergeStrategy
);

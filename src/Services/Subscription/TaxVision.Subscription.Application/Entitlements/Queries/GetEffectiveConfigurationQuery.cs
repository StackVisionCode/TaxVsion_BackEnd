namespace TaxVision.Subscription.Application.Entitlements.Queries;

/// <summary>F11 (COM-012): de dónde sale cada valor de una oficina. Solo PlatformAdmin.</summary>
public sealed record GetEffectiveConfigurationQuery(Guid TenantId);

public sealed record EffectiveConfigurationResponse(
    Guid TenantId,
    string PlanCode,
    Guid PlanVersionId,
    int PlanVersionNumber,
    string SubscriptionStatus,
    IReadOnlyList<EffectiveConfigurationEntryResponse> Entries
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
    string Source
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

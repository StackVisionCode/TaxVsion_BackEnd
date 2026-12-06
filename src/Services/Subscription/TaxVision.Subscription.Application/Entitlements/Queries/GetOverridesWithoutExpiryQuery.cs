using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.Entitlements.Queries;

/// <summary>F11: excepciones sin vencimiento de todas las oficinas, para que el PlatformAdmin las revise.</summary>
public sealed record GetOverridesWithoutExpiryQuery(int Take = 200, PlatformOperatorStamp? Operator = null);

public sealed record OverrideWithoutExpiryResponse(
    Guid TenantId,
    string Key,
    string ValueType,
    string Value,
    string Reason,
    Guid GrantedBy,
    DateTime GrantedAtUtc,
    DateTime UpdatedAtUtc
);

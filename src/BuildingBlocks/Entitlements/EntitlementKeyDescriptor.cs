namespace BuildingBlocks.Entitlements;

/// <summary>
/// Metadatos de una clave de entitlement: cómo se interpreta, en qué unidad y período, cómo la combina un add-on,
/// su rango técnico, si admite ilimitado, quién la hace cumplir y qué pasa sin dato. El valor por defecto no vive
/// aquí: lo da el catálogo de plataforma de Subscription.
/// </summary>
public sealed record EntitlementKeyDescriptor
{
    public required string Key { get; init; }
    public required EntitlementKind Kind { get; init; }
    public required EntitlementDataType ValueType { get; init; }

    /// <summary>Unidad visible (<c>seat</c>, <c>minute</c>, <c>byte</c>…); null en las features.</summary>
    public string? Unit { get; init; }

    public required EntitlementPeriod Period { get; init; }
    public required EntitlementAddOnRule AddOnRule { get; init; }
    public EntitlementOverrideRule OverrideRule { get; init; } = EntitlementOverrideRule.Replace;

    /// <summary>null = sin mínimo técnico.</summary>
    public long? TechnicalMin { get; init; }

    /// <summary>null = sin máximo técnico.</summary>
    public long? TechnicalMax { get; init; }

    public bool AllowsUnlimited { get; init; }

    /// <summary>Contexto que la hace cumplir y publica su uso.</summary>
    public required string OwnerContext { get; init; }

    public required EntitlementFailureMode FailureMode { get; init; }
    public bool Billable { get; init; } = true;
    public required EntitlementLabels Labels { get; init; }

    /// <summary>Compara un valor con el rango técnico. Un valor no numérico (feature, texto) siempre cabe.</summary>
    public EntitlementRangeVerdict CheckRange(EntitlementValue value)
    {
        if (value.State == EntitlementValueState.Unlimited)
            return AllowsUnlimited ? EntitlementRangeVerdict.Within : EntitlementRangeVerdict.UnlimitedNotAllowed;

        if (value is not { State: EntitlementValueState.Limited, Limit: { } limit })
            return EntitlementRangeVerdict.Within;

        if (TechnicalMax is { } max && limit > max)
            return EntitlementRangeVerdict.ExceedsTechnicalMaximum;

        if (TechnicalMin is { } min && limit < min)
            return EntitlementRangeVerdict.BelowTechnicalMinimum;

        return EntitlementRangeVerdict.Within;
    }
}

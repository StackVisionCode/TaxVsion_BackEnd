namespace TaxVision.Auth.Domain.Tenants;

/// <summary>Estado de una aplicación y, en gracia, hasta cuándo.</summary>
public readonly record struct ApplicationAccessStatus(ApplicationAccessState State, DateTime? GraceEndsAtUtc)
{
    public static readonly ApplicationAccessStatus Allowed = new(ApplicationAccessState.Allowed, null);
    public static readonly ApplicationAccessStatus NotIncluded = new(ApplicationAccessState.NotIncluded, null);
}

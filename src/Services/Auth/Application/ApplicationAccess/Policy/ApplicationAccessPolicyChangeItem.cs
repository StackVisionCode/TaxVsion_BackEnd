namespace TaxVision.Auth.Application.ApplicationAccess.Policy;

/// <summary>Un cambio del historial del interruptor del acceso por aplicación.</summary>
public sealed record ApplicationAccessPolicyChangeItem(
    string Setting,
    string Before,
    string After,
    string Reason,
    Guid ChangedBy,
    DateTime AtUtc
);

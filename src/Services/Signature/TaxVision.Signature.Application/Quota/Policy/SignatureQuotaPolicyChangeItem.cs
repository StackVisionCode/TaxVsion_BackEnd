namespace TaxVision.Signature.Application.Quota.Policy;

/// <summary>Un cambio del historial de la política de la cuota.</summary>
public sealed record SignatureQuotaPolicyChangeItem(
    string Setting,
    string Before,
    string After,
    string Reason,
    Guid ChangedBy,
    DateTime AtUtc
);

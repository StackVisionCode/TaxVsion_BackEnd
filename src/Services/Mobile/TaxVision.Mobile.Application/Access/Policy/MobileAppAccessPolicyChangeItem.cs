namespace TaxVision.Mobile.Application.Access.Policy;

/// <summary>Un cambio del historial de la política de acceso a la app.</summary>
public sealed record MobileAppAccessPolicyChangeItem(
    string Setting,
    string Before,
    string After,
    string Reason,
    Guid ChangedBy,
    DateTime AtUtc
);

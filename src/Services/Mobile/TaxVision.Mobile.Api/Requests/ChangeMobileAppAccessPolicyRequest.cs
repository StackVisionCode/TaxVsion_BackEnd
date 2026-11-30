namespace TaxVision.Mobile.Api.Requests;

/// <summary>PlatformAdmin cambia el modo del acceso a la app (<c>Off</c>, <c>Measure</c>, <c>Enforce</c>) con motivo.</summary>
public sealed record ChangeMobileAppAccessPolicyRequest(string? Mode, string? Reason);

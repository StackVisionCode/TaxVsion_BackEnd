namespace TaxVision.Signature.Api.Requests;

/// <summary>PlatformAdmin cambia el modo de la cuota de firmas (<c>Off</c>, <c>Measure</c>, <c>Enforce</c>) con motivo.</summary>
public sealed record ChangeSignatureQuotaPolicyRequest(string? Mode, string? Reason);

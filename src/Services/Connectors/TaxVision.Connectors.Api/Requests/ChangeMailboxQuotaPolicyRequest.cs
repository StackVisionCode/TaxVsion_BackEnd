namespace TaxVision.Connectors.Api.Requests;

/// <summary>PlatformAdmin cambia el modo del tope de buzones (<c>Off</c>, <c>Measure</c>, <c>Enforce</c>) con motivo.</summary>
public sealed record ChangeMailboxQuotaPolicyRequest(string? Mode, string? Reason);

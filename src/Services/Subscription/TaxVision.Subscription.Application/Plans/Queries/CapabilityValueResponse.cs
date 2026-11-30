namespace TaxVision.Subscription.Application.Plans.Queries;

/// <summary>
/// <c>Enabled</c>, <c>Disabled</c>, <c>Limited</c> (con <see cref="Limit"/>), <c>Unlimited</c> o <c>Text</c> (con
/// <see cref="Text"/>, p. ej. canales de verificación).
/// </summary>
public sealed record CapabilityValueResponse(string State, long? Limit = null, string? Text = null);

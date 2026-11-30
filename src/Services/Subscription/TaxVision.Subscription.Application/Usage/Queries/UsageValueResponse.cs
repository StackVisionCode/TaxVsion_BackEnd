namespace TaxVision.Subscription.Application.Usage.Queries;

/// <summary>Valor explícito: <c>Limited</c> (con límite), <c>Unlimited</c>, <c>Disabled</c>, <c>Enabled</c> o <c>NotConfigured</c>.</summary>
public sealed record UsageValueResponse(string State, long? Limit);

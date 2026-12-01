namespace TaxVision.Connectors.Application.Accounts;

/// <summary><c>PUT /connectors/accounts/{accountId}/default-sender</c>: el buzón de oficina que firma los automáticos.</summary>
public sealed record SetDefaultSenderCommand(Guid TenantId, Guid AccountId);

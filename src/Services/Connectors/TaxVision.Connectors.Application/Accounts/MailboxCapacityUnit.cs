namespace TaxVision.Connectors.Application.Accounts;

/// <summary>Unidad reservada para un buzón mientras se conecta; se confirma al guardarlo o se devuelve si falla.</summary>
public sealed record MailboxCapacityUnit(Guid TenantId, Guid AccountId, string OperationId);

namespace TaxVision.Connectors.Application.Accounts;

/// <summary>Lee del libro (solo lectura) las unidades de un buzón.</summary>
public interface IMailboxCapacityUnits
{
    Task<MailboxUnitHistory> GetAsync(Guid tenantId, Guid accountId, CancellationToken ct);
}

namespace TaxVision.Connectors.Application.Accounts;

/// <summary>Tope de buzones de la oficina según su foto de derechos local. Null = ilimitado.</summary>
public interface IMailboxLimitReader
{
    Task<long?> GetLimitAsync(Guid tenantId, CancellationToken ct);
}

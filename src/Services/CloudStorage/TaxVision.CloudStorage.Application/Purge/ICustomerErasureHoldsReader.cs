namespace TaxVision.CloudStorage.Application.Purge;

/// <summary>PB-07: lo que impide borrar un cliente en CloudStorage (archivos en legal hold).</summary>
public interface ICustomerErasureHoldsReader
{
    Task<int> CountLegalHeldFilesAsync(Guid tenantId, Guid customerId, CancellationToken ct);
}

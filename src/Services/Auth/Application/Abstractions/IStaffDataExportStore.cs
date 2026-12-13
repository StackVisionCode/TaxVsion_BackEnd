namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Guarda por poco tiempo el archivo de "Download my data"; solo lo abre el mismo usuario.</summary>
public interface IStaffDataExportStore
{
    Task<Guid> SaveAsync(Guid userId, byte[] content, TimeSpan ttl, CancellationToken ct);

    Task<byte[]?> GetAsync(Guid userId, Guid token, CancellationToken ct);
}

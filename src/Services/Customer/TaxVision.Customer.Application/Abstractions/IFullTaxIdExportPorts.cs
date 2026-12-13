using TaxVision.Customer.Domain.Relations;

namespace TaxVision.Customer.Application.Abstractions;

/// <summary>Archivo cifrado a la espera de descarga, con la oficina y el administrador que lo pidió.</summary>
public sealed record FullTaxIdExportFile(Guid TenantId, Guid RequestedByUserId, string FileName, byte[] Content);

/// <summary>CP-08 (D-45): guarda el archivo por el hash del token hasta que vence; vencido, se borra solo.</summary>
public interface IFullTaxIdExportStore
{
    Task SaveAsync(string tokenHash, FullTaxIdExportFile file, TimeSpan lifetime, CancellationToken ct);

    /// <summary><c>null</c> si no existe o venció. Leerlo no lo gasta: el enlace sirve varias veces.</summary>
    Task<FullTaxIdExportFile?> FindAsync(string tokenHash, CancellationToken ct);
}

/// <summary>Arma el CSV dentro de un ZIP cifrado con contraseña (AES-256).</summary>
public interface IProtectedCsvArchive
{
    byte[] Write(
        string csvFileName,
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string?>> rows,
        string password
    );
}

/// <summary>Cónyuge, dependiente u otra relación fiscal de un cliente, con su identificador cifrado.</summary>
public sealed record RelatedTaxIdentifier(
    Guid CustomerId,
    string Name,
    RelationshipKind Relationship,
    RelationPurpose Purposes,
    bool IsActive,
    string? Email,
    string? Phone,
    byte[] Cipher
);

/// <summary>Identificadores fiscales cifrados de un grupo de clientes de la oficina.</summary>
public interface ITaxIdentifierCipherReader
{
    Task<IReadOnlyDictionary<Guid, byte[]>> ReadAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> customerIds,
        CancellationToken ct
    );

    /// <summary>Los de sus cónyuges y dependientes, por cliente. También los de relaciones dadas de baja.</summary>
    Task<ILookup<Guid, RelatedTaxIdentifier>> ReadRelatedAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> customerIds,
        CancellationToken ct
    );
}

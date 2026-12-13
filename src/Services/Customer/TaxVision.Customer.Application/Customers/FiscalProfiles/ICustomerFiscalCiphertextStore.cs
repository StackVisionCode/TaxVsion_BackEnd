namespace TaxVision.Customer.Application.Customers.FiscalProfiles;

/// <summary>
/// Conteo y re-cifrado del ciphertext fiscal de Customer (B-9/X-9): SSN/EIN de perfiles de cliente y de
/// relaciones. El re-cifrado commitea cada lote, así que una interrupción no pierde lo hecho —las filas
/// re-cifradas quedan en la versión actual y salen del filtro en el siguiente arranque. El conteo es una
/// agregación por versión (GROUP BY sobre la columna), sin descifrar y sin tag de tenant (cardinalidad).
/// </summary>
public interface ICustomerFiscalCiphertextStore
{
    Task<IReadOnlyDictionary<short, long>> CountByKeyVersionAsync(CancellationToken ct = default);

    Task<CustomerFiscalReEncryptionReport> ReEncryptToCurrentAsync(int batchSize, CancellationToken ct = default);

    /// <summary>F3-01 (SP-30): pasa a cifrado el AGI que quedó en claro. Devuelve cuántas filas movió.</summary>
    Task<long> MoveLegacyAgiAsync(int batchSize, CancellationToken ct = default);

    /// <summary>F3-01 (D-67): pasa a cifrado la fecha de nacimiento que quedó en claro (clientes y dependientes).</summary>
    Task<long> MoveLegacyDateOfBirthAsync(int batchSize, CancellationToken ct = default);

    /// <summary>F3-01 (D-69): pasa a la clave actual la fecha de nacimiento cifrada con otra clave (y su huella).</summary>
    Task<long> ReEncryptDateOfBirthAsync(int batchSize, CancellationToken ct = default, Guid? onlyTenantId = null);
}

public sealed record CustomerFiscalReEncryptionReport(
    short CurrentKeyVersion,
    IReadOnlyList<CustomerFiscalTableReEncryption> Tables
)
{
    public long Total => Tables.Sum(table => table.ReEncrypted);
}

public sealed record CustomerFiscalTableReEncryption(string Table, long ReEncrypted);

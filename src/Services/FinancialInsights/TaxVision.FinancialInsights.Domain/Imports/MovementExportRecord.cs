using BuildingBlocks.Domain;

namespace TaxVision.FinancialInsights.Domain.Imports;

/// <summary>
/// F3-02 (SP-35): rastro de cada CSV de movimientos que se descarga. Guarda quién, de qué cliente, cuándo, cuántas
/// filas y el rango de fechas; nunca el contenido. Solo de inserción.
/// </summary>
public sealed class MovementExportRecord : ITenantOwned
{
    private MovementExportRecord() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid CustomerId { get; private set; }

    // Quién descargó: procedencia, el retiro del usuario no la toca.
    [UserReference(UserReferenceKind.Provenance)]
    public Guid ExportedBy { get; private set; }

    public DateTime ExportedAtUtc { get; private set; }
    public int RowCount { get; private set; }
    public DateOnly? FromDate { get; private set; }
    public DateOnly? ToDate { get; private set; }

    // Un intento de moverlo de tenant se ignora; nace con el de la descarga.
    void ITenantOwned.SetTenant(Guid tenantId)
    {
        if (TenantGuard.CanAssign(TenantId, tenantId).IsSuccess)
            TenantId = tenantId;
    }

    public static MovementExportRecord Record(
        Guid tenantId,
        Guid customerId,
        Guid exportedBy,
        int rowCount,
        DateOnly? fromDate,
        DateOnly? toDate,
        DateTime nowUtc
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CustomerId = customerId,
            ExportedBy = exportedBy,
            ExportedAtUtc = nowUtc,
            RowCount = rowCount,
            FromDate = fromDate,
            ToDate = toDate,
        };
}

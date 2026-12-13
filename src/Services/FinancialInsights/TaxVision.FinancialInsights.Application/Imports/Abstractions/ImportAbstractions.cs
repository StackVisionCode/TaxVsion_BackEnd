using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Projections;

namespace TaxVision.FinancialInsights.Application.Imports.Abstractions;

/// <summary>Lotes por tenant explícito (sin depender del filtro global).</summary>
public interface IImportBatchRepository
{
    Task<ImportBatch?> GetAsync(Guid tenantId, Guid batchId, CancellationToken ct = default);

    Task<ImportBatch?> GetForCustomerAsync(
        Guid tenantId,
        Guid customerId,
        Guid batchId,
        CancellationToken ct = default
    );

    Task<ImportBatch?> GetByFileAsync(Guid tenantId, Guid fileId, CancellationToken ct = default);

    Task<ImportBatch?> GetByDocumentAsync(Guid tenantId, Guid documentId, CancellationToken ct = default);

    Task<bool> AnyFileRegisteredAsync(Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken ct = default);

    /// <summary>
    /// El cliente ya tiene un documento vivo (no rechazado, fallido ni retenido sin analizar) con alguno de esos
    /// contenidos. <paramref name="exceptFileId"/> deja fuera al propio archivo.
    /// </summary>
    Task<bool> HoldsContentAsync(
        Guid tenantId,
        Guid customerId,
        IReadOnlyCollection<string> contentHashes,
        Guid? exceptFileId,
        CancellationToken ct = default
    );

    /// <summary>Otro estado analizado del cliente, de la misma cuenta, cubre parte de ese periodo.</summary>
    Task<bool> AnyOverlappingStatementAsync(
        Guid tenantId,
        Guid customerId,
        Guid exceptDocumentId,
        string accountLast4,
        DateOnly start,
        DateOnly end,
        CancellationToken ct = default
    );

    /// <summary>Guarda el lote nuevo. <c>false</c> si otro lote registró uno de sus archivos al mismo tiempo.</summary>
    Task<bool> TryAddAsync(ImportBatch batch, CancellationToken ct = default);

    Task<PagedResult<ImportBatchSummaryView>> ListAsync(
        ImportBatchListFilter filter,
        int page,
        int pageSize,
        CancellationToken ct = default
    );

    /// <summary>Archivo de cada documento de los lotes del tenant, para el backfill de orígenes.</summary>
    Task<IReadOnlyList<ImportBatchFile>> ListFilesAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Documentos de los lotes del tenant cuyo archivo está en <paramref name="fileIds"/>.</summary>
    Task<IReadOnlyList<ImportBatchFile>> ListFilesByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> fileIds,
        CancellationToken ct = default
    );
}

public sealed record ImportBatchFile(Guid BatchId, Guid CustomerId, Guid FileId);

/// <summary>
/// Publica una página de declaraciones de origen en su propia transacción con outbox: o salen todas o ninguna.
/// Lo usa el backfill, que recorre todos los lotes del tenant.
/// </summary>
public interface IFileSourceDeclarationPublisher
{
    Task<Result> PublishAsync(IReadOnlyList<FileSourceDeclaredIntegrationEvent> page, CancellationToken ct = default);
}

/// <param name="AssignedToUserId">Con valor, solo lotes de clientes asignados a ese usuario.</param>
public sealed record ImportBatchListFilter(
    Guid TenantId,
    Guid? CustomerId,
    ImportDocumentStatus? Status,
    Guid? AssignedToUserId
);

/// <summary>F3-02 (SP-35): rastro de las descargas del CSV de movimientos.</summary>
public interface IMovementExportRecordRepository
{
    Task AddAsync(MovementExportRecord record, CancellationToken ct = default);
}

public interface IFinancialMovementRepository
{
    Task<IReadOnlyList<FinancialMovementView>> ListByDocumentsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> documentIds,
        CancellationToken ct = default
    );

    /// <summary>El movimiento para corregirlo (con seguimiento de cambios).</summary>
    Task<FinancialMovement?> GetAsync(Guid tenantId, Guid movementId, CancellationToken ct = default);

    /// <summary>Los movimientos pedidos que existen en la oficina, para corregirlos.</summary>
    Task<IReadOnlyList<FinancialMovement>> ListByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> movementIds,
        CancellationToken ct = default
    );

    Task<Guid?> FindCustomerIdAsync(Guid tenantId, Guid movementId, CancellationToken ct = default);

    /// <summary>Historial de un movimiento, del más nuevo al más viejo.</summary>
    Task<IReadOnlyList<FinancialMovementChangeView>> ListChangesAsync(
        Guid tenantId,
        Guid movementId,
        CancellationToken ct = default
    );

    void Add(FinancialMovement movement);

    /// <summary>D-57: cuántos movimientos salieron de un archivo, por cliente (para la visibilidad).</summary>
    Task<IReadOnlyList<FileMovementGroup>> CountByFileAsync(Guid tenantId, Guid fileId, CancellationToken ct = default);

    /// <summary>D-57: marca para borrar los movimientos de un archivo y su historial; guarda quien llama.</summary>
    Task<int> RemoveByFileAsync(Guid tenantId, Guid fileId, CancellationToken ct = default);
}

public sealed record FileMovementGroup(Guid CustomerId, int Count);

public interface IAiReservationRepository
{
    Task<bool> ExistsForDocumentAsync(Guid tenantId, Guid documentId, CancellationToken ct = default);

    Task<AiProcessingReservation?> GetForDocumentAsync(Guid tenantId, Guid documentId, CancellationToken ct = default);

    /// <summary>Devuelve el cupo de un documento que no llegó a usarlo. Se guarda con la unidad de trabajo.</summary>
    void Remove(AiProcessingReservation reservation);
}

/// <summary>Lecturas de las proyecciones locales que deciden el acceso, sin llamadas HTTP.</summary>
public interface IFinancialAccessReader
{
    Task<TenantDirectoryProjection?> FindTenantAsync(Guid tenantId, CancellationToken ct = default);

    Task<CustomerDirectoryProjection?> FindCustomerAsync(
        Guid tenantId,
        Guid customerId,
        CancellationToken ct = default
    );

    Task<bool> IsCustomerAssignedAsync(Guid tenantId, Guid customerId, Guid userId, CancellationToken ct = default);
}

public enum ImportFileState
{
    Unavailable,
    Ineligible,
    AwaitingScan,
    Ready,
}

/// <summary>Lo que CloudStorage dice del archivo. El hash solo se conoce cuando el escaneo terminó.</summary>
public sealed record ImportFileCheck(ImportFileState State, string? ContentHash = null)
{
    public static implicit operator ImportFileCheck(ImportFileState state) => new(state);
}

/// <summary>Estado del archivo en CloudStorage; necesita sus metadatos, por eso es la única consulta remota.</summary>
public interface IImportFileGateway
{
    Task<ImportFileCheck> CheckAsync(Guid fileId, Guid customerId, CancellationToken ct = default);
}

public sealed record TenantEntitlementsSnapshot(
    string PlanCode,
    long RevisionNumber,
    IReadOnlyList<string> EnabledModules,
    int? DocumentsPerMonth
);

/// <summary>Trae el plan del tenant cuando la proyección local aún no existe. Devuelve null si no puede.</summary>
public interface ITenantEntitlementsSnapshotClient
{
    Task<TenantEntitlementsSnapshot?> FetchAsync(Guid tenantId, CancellationToken ct = default);
}

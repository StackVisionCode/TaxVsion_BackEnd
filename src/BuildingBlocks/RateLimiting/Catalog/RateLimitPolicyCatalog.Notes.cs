namespace BuildingBlocks.RateLimiting;

public static partial class RateLimitPolicyCatalog
{
    public static readonly RateLimitPolicyDefinition NotesGet = Define(
        "notes.f.get",
        RateLimitCategory.F,
        RateLimitPartitionDimension.Tenant | RateLimitPartitionDimension.User,
        [RateLimitPartitionDimension.Tenant],
        quota: 300,
        windowSeconds: 60,
        RateLimitAlgorithm.TokenBucket,
        overlayQuota: 3000
    );

    // POST /notes/files/visibility — la llama CloudStorage con el token del usuario (biblioteca de archivos). Cuota
    // propia para no gastar la de notes.f.list con la que el usuario trabaja en Notes.
    public static readonly RateLimitPolicyDefinition NotesFileVisibility = Define(
        "notes.f.file_visibility",
        RateLimitCategory.F,
        RateLimitPartitionDimension.Tenant | RateLimitPartitionDimension.User,
        [RateLimitPartitionDimension.Tenant],
        quota: 600,
        windowSeconds: 60,
        RateLimitAlgorithm.TokenBucket,
        overlayQuota: 6000
    );

    // Compartida por ListByReference + ListMine (NotesController) — mismo perfil de lectura paginada.
    public static readonly RateLimitPolicyDefinition NotesList = Define(
        "notes.f.list",
        RateLimitCategory.F,
        RateLimitPartitionDimension.Tenant | RateLimitPartitionDimension.User,
        [RateLimitPartitionDimension.Tenant],
        quota: 300,
        windowSeconds: 60,
        RateLimitAlgorithm.TokenBucket,
        overlayQuota: 3000
    );

    // CustomerPortal leyendo sus propias notas ClientVisible.
    public static readonly RateLimitPolicyDefinition NotesPortalRead = Define(
        "notes.f.portal_read",
        RateLimitCategory.F,
        RateLimitPartitionDimension.Tenant | RateLimitPartitionDimension.User,
        [RateLimitPartitionDimension.Tenant],
        quota: 300,
        windowSeconds: 60,
        RateLimitAlgorithm.TokenBucket,
        overlayQuota: 3000
    );

    public static readonly RateLimitPolicyDefinition NotesCreate = Define(
        "notes.g.create",
        RateLimitCategory.G,
        RateLimitPartitionDimension.Tenant | RateLimitPartitionDimension.User,
        [RateLimitPartitionDimension.Tenant],
        quota: 60,
        windowSeconds: 60,
        RateLimitAlgorithm.TokenBucket,
        overlayQuota: 600
    );

    // Compartida por UpdateContent/ChangeVisibility/Pin/Unpin/SetColor/Archive/Restore/Delete/
    // AttachFile/DetachFile — todas escrituras simples sobre una nota existente.
    public static readonly RateLimitPolicyDefinition NotesWrite = Define(
        "notes.g.write",
        RateLimitCategory.G,
        RateLimitPartitionDimension.Tenant | RateLimitPartitionDimension.User,
        [RateLimitPartitionDimension.Tenant],
        quota: 60,
        windowSeconds: 60,
        RateLimitAlgorithm.TokenBucket,
        overlayQuota: 600
    );

    // Búsqueda simple sobre ContentPreview (sin full-text en v1) — más costosa que un GET normal.
    public static readonly RateLimitPolicyDefinition NotesSearch = Define(
        "notes.h.search",
        RateLimitCategory.H,
        RateLimitPartitionDimension.Tenant | RateLimitPartitionDimension.User,
        [RateLimitPartitionDimension.Tenant],
        quota: 60,
        windowSeconds: 60,
        RateLimitAlgorithm.TokenBucket,
        overlayQuota: 600
    );

    // CP-08 (D-45): NotesExportsController.Notes — ZIP con las notas de la oficina. Por usuario y con cupo corto,
    // como signature.i.document_export: es la salida de la oficina, no una descarga diaria.
    public static readonly RateLimitPolicyDefinition NotesOfficeExport = Define(
        "notes.i.office_export",
        RateLimitCategory.I,
        RateLimitPartitionDimension.User,
        [],
        quota: 5,
        windowSeconds: 600,
        RateLimitAlgorithm.FixedWindow
    );
}

using System.IO.Compression;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Api.Common;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files;
using TaxVision.CloudStorage.Application.Files.Commands;
using TaxVision.CloudStorage.Application.Files.LegalHold;
using TaxVision.CloudStorage.Application.Files.Queries;
using TaxVision.CloudStorage.Application.Folders;
using TaxVision.CloudStorage.Application.Sharing;
using TaxVision.CloudStorage.Domain.Files;
using Wolverine;

namespace TaxVision.CloudStorage.Api.Controllers;

[ApiController]
[Route("storage/files")]
[Authorize]
public sealed class FilesController(
    IMessageBus bus,
    ICorrelationContext correlation,
    IObjectStorage storage,
    IOptions<CloudStorageOptions> storageOptions,
    IStorageActorScopeResolver scopeResolver
) : ControllerBase
{
    // El aviso del origen del archivo (FileSourceDeclared) puede guardar justo a la vez que el final de la subida.
    private const int CompleteUploadAttempts = 3;

    [HttpPost("uploads")]
    [HasPermission(CloudStoragePermissions.FileUpload)]
    [AllowActorTypes(
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.PlatformAdmin,
        ActorType.CustomerPortal,
        // Communication media la subida de adjuntos de chat con su token de servicio
        // (ownerType=Communication, que el scope por-dueno de un CustomerPortal no puede crear).
        // Mismo patron M2M que download-url mas abajo.
        ActorType.Service
    )]
    [RateLimit("cloudstorage.i.upload")]
    [ProducesResponseType<InitiatedUploadResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> InitiateUpload(InitiateUploadRequest request, CancellationToken ct)
    {
        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<InitiatedUploadResponse>>(
            new InitiateUploadCommand(tenantId, actorId, scope, request, AuditContext()),
            ct
        );
        return result.IsSuccess
            ? CreatedAtAction(nameof(GetById), new { fileId = result.Value.FileId }, result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{fileId:guid}/complete")]
    [HasPermission(CloudStoragePermissions.FileUpload)]
    [AllowActorTypes(
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.PlatformAdmin,
        ActorType.CustomerPortal,
        // Ver InitiateUpload: Communication finaliza la subida mediada como Service.
        ActorType.Service
    )]
    [RateLimit("cloudstorage.g.upload_complete")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> CompleteUpload(Guid fileId, CancellationToken ct)
    {
        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        var command = new CompleteUploadCommand(tenantId, actorId, scope, fileId, AuditContext());
        var result = await PublicShareConflictRetry.InvokeAsync(
            token => bus.InvokeAsync<Result>(command, token),
            CompleteUploadAttempts,
            ct
        );
        return result.IsSuccess
            ? AcceptedAtAction(nameof(GetById), new { fileId }, new { fileId, status = "PendingScan" })
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Fase U — arranca un upload multiparte: el browser sube cada parte directo a MinIO con las URLs devueltas, sin pasar por CloudStorage.</summary>
    [HttpPost("uploads/initiate-multipart")]
    [HasPermission(CloudStoragePermissions.FileUpload)]
    [AllowActorTypes(
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.PlatformAdmin,
        ActorType.CustomerPortal
    )]
    [RateLimit("cloudstorage.i.upload")]
    [ProducesResponseType<InitiatedMultipartUploadResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> InitiateMultipartUpload(
        InitiateMultipartUploadRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<InitiatedMultipartUploadResponse>>(
            new InitiateMultipartUploadCommand(tenantId, actorId, scope, request, AuditContext()),
            ct
        );
        return result.IsSuccess
            ? CreatedAtAction(nameof(GetById), new { fileId = result.Value.FileId }, result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Fase U — ensambla las partes ya subidas y sigue el mismo pipeline que el complete de un solo POST (verificar tamano, disparar escaneo).</summary>
    [HttpPost("{fileId:guid}/complete-multipart")]
    [HasPermission(CloudStoragePermissions.FileUpload)]
    [AllowActorTypes(
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.PlatformAdmin,
        ActorType.CustomerPortal
    )]
    [RateLimit("cloudstorage.g.upload_complete")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> CompleteMultipartUpload(
        Guid fileId,
        CompleteMultipartUploadRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        // Solo se choca al guardar, con las partes ya unidas: el reintento no las vuelve a unir.
        object command = new CompleteMultipartUploadCommand(tenantId, actorId, scope, fileId, request, AuditContext());
        var result = await PublicShareConflictRetry.InvokeAsync(
            token =>
            {
                var current = command;
                command = new CompleteUploadCommand(tenantId, actorId, scope, fileId, AuditContext());
                return bus.InvokeAsync<Result>(current, token);
            },
            CompleteUploadAttempts,
            ct
        );
        return result.IsSuccess
            ? AcceptedAtAction(nameof(GetById), new { fileId }, new { fileId, status = "PendingScan" })
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("{fileId:guid}")]
    [HasPermission(CloudStoragePermissions.FileView)]
    [AllowActorTypes(
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.PlatformAdmin,
        ActorType.CustomerPortal,
        // Communication (y otros M2M con cloudstorage.file.view) leen metadata de un archivo vía token
        // de servicio — p.ej. nombre/tamaño de un adjunto de chat. Mismo criterio que download-url más
        // abajo (Hardening Fase 9): sin esto el ActorTypeAuthorizationFilter devolvía 403 antes del
        // chequeo de permiso. La autorización real la sigue haciendo Scope.CanAccess(file) en la query.
        ActorType.Service
    )]
    [RateLimit("cloudstorage.f.file_get")]
    [ProducesResponseType<FileResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById(Guid fileId, CancellationToken ct)
    {
        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        scope = await scopeResolver.ResolveAsync(User, tenantId, actorId, scope, ct);
        var result = await bus.InvokeAsync<Result<FileResponse>>(new GetFileQuery(tenantId, scope, fileId), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet]
    [ClosedOfficePortalRoute]
    [HasPermission(CloudStoragePermissions.FileView)]
    [AllowActorTypes(
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.PlatformAdmin,
        ActorType.CustomerPortal
    )]
    [RateLimit("cloudstorage.f.file_list")]
    [ProducesResponseType<IReadOnlyList<FileResponse>>(StatusCodes.Status200OK)]
    // ownerType/ownerId son un filtro OPCIONAL solo para staff (ej. todos los archivos de un
    // customer, cross-carpeta). Un actor CustomerPortal los ignora: su alcance ya queda forzado
    // a su propio customerId en el handler/repo (nunca puede ver otro dueno).
    // folderType: filtro opcional; sin él, Avatars (fotos de perfil) nunca aparece en el listado.
    public async Task<IActionResult> List(
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50,
        [FromQuery] OwnerType? ownerType = null,
        [FromQuery] Guid? ownerId = null,
        [FromQuery] FolderType? folderType = null,
        CancellationToken ct = default
    )
    {
        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        scope = await scopeResolver.ResolveAsync(User, tenantId, actorId, scope, ct);
        var result = await bus.InvokeAsync<IReadOnlyList<FileResponse>>(
            new ListFilesQuery(tenantId, scope, ownerType, ownerId, skip, take, folderType),
            ct
        );
        return Ok(result);
    }

    // Resumen del widget Documents: rama Documents de la biblioteca, mismo recorte que el listado, días de la oficina.
    [HttpGet("summary")]
    [HasPermission(CloudStoragePermissions.FileView)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("cloudstorage.f.file_list")]
    [ProducesResponseType<FileSummaryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Summary(
        [FromQuery] int days = FileSummaryLimits.DefaultDays,
        CancellationToken ct = default
    )
    {
        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        scope = await scopeResolver.ResolveAsync(User, tenantId, actorId, scope, ct);
        var result = await bus.InvokeAsync<Result<FileSummaryResponse>>(
            new GetFileSummaryQuery(tenantId, scope, days),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{fileId:guid}/download-url")]
    [ClosedTenantExportRoute]
    [ClosedOfficePortalRoute]
    [HasPermission(CloudStoragePermissions.FileDownload)]
    [AllowActorTypes(
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.PlatformAdmin,
        ActorType.CustomerPortal,
        // Scribe (y cualquier otro M2M client con permiso cloudstorage.file.download) llama este
        // mismo endpoint vía token de servicio (client-credentials) para bajar logos/base layouts
        // — ver CloudStorageClient.FetchDownloadUrlAsync en Scribe. El allowlist nunca se actualizó
        // cuando esa integración M2M se conectó (Hardening Fase 9), así que todo intento fallaba
        // con 403 en ActorTypeAuthorizationFilter antes de llegar siquiera al chequeo de permiso.
        ActorType.Service
    )]
    [RateLimit("cloudstorage.f.download_url")]
    [ProducesResponseType<DownloadUrlResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> IssueDownloadUrl(Guid fileId, [FromQuery] string? purpose, CancellationToken ct)
    {
        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        scope = await scopeResolver.ResolveAsync(User, tenantId, actorId, scope, ct);
        // `?purpose=preview` = URL para el visor (capacidad Preview, inline); sin él, descarga.
        var forPreview = string.Equals(purpose, "preview", StringComparison.OrdinalIgnoreCase);
        var result = await bus.InvokeAsync<Result<DownloadUrlResponse>>(
            new IssueDownloadUrlQuery(tenantId, actorId, scope, fileId, AuditContext(), forPreview),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Fase B2/B2.1 — descarga varios archivos y/o carpetas completas (recursivo)
    /// como un unico .zip, streameado directo al Response.Body. Deliberadamente
    /// NO pasa por bus.InvokeAsync para los bytes en si (un Wolverine handler no
    /// tiene acceso a HttpResponse) — solo la validacion/auditoria/resolucion de
    /// carpetas (PrepareZipDownloadQuery) va por el bus, igual que el resto del
    /// controller. Si MinIO falla a mitad de stream, los headers ya se mandaron
    /// (200 + Content-Type) y la conexion se corta en seco — no hay forma de
    /// degradar a una respuesta de error prolija una vez que el streaming
    /// arranco; es una limitacion inherente a este tipo de endpoint, no un gap.
    /// </summary>
    [HttpPost("zip")]
    [ClosedTenantExportRoute]
    [ClosedOfficePortalRoute]
    [HasPermission(CloudStoragePermissions.FileDownload)]
    [AllowActorTypes(
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.PlatformAdmin,
        ActorType.CustomerPortal
    )]
    [RateLimit("cloudstorage.i.zip_download")]
    public async Task<IActionResult> DownloadZip(ZipDownloadRequest request, CancellationToken ct)
    {
        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        scope = await scopeResolver.ResolveAsync(User, tenantId, actorId, scope, ct);
        var plan = await bus.InvokeAsync<Result<ZipDownloadPlan>>(
            new PrepareZipDownloadQuery(
                tenantId,
                actorId,
                scope,
                request.FileIds,
                request.FolderIds ?? [],
                AuditContext()
            ),
            ct
        );
        if (plan.IsFailure)
            return StatusCode(plan.Error.ToHttpStatusCode(), plan.Error);

        var archiveName = $"taxvision-export-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip";
        Response.ContentType = "application/zip";
        Response.Headers.ContentDisposition = $"attachment; filename=\"{archiveName}\"";

        // ZipArchive escribe el directorio central/data-descriptors de forma SÍNCRONA al cerrar; Kestrel
        // prohíbe IO síncrono por defecto (revienta con 500 a mitad del stream). Se habilita solo aquí.
        HttpContext.Features.Get<IHttpBodyControlFeature>()!.AllowSynchronousIO = true;
        var mainBucket = storageOptions.Value.MainBucket;
        using (var zip = new ZipArchive(Response.Body, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in plan.Value.Entries)
            {
                var zipEntry = zip.CreateEntry(entry.EntryName, CompressionLevel.Fastest);
                await using var entryStream = zipEntry.Open();
                await storage.DownloadAsync(mainBucket, entry.ObjectKey, entryStream, ct);
            }
        }
        return new EmptyResult();
    }

    // Service: Customer (archivo de una importación procesada) y Tenant (logo reemplazado) borran lo que subieron.
    [HttpDelete("{fileId:guid}")]
    [HasPermission(CloudStoragePermissions.FileDelete)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin, ActorType.Service)]
    [RateLimit("cloudstorage.g.file_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid fileId, CancellationToken ct)
    {
        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        scope = await scopeResolver.ResolveAsync(User, tenantId, actorId, scope, ct);
        var result = await bus.InvokeAsync<Result>(
            new DeleteFileCommand(tenantId, actorId, scope, fileId, AuditContext()),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record MoveToFolderRequest(Guid? FolderId);

    /// <summary>Fase C2 — mueve el archivo a otra carpeta navegable (o a la raiz con FolderId=null). No toca MinIO.</summary>
    [HttpPut("{fileId:guid}/folder")]
    [HasPermission(CloudStoragePermissions.FolderManage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("cloudstorage.g.file_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> MoveToFolder(Guid fileId, MoveToFolderRequest request, CancellationToken ct)
    {
        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        scope = await scopeResolver.ResolveAsync(User, tenantId, actorId, scope, ct);
        var result = await bus.InvokeAsync<Result>(
            new MoveFileToFolderCommand(tenantId, actorId, scope, fileId, request.FolderId, AuditContext()),
            ct
        );
        if (result.IsSuccess)
            return NoContent();

        // En la papelera: es un conflicto de estado. El mapeo común deja este código en 400.
        var status =
            result.Error == FileErrors.InvalidTransition
                ? StatusCodes.Status409Conflict
                : result.Error.ToHttpStatusCode();
        return StatusCode(status, result.Error);
    }

    [HttpPost("{fileId:guid}/copies")]
    [HasPermission(CloudStoragePermissions.FileUpload)]
    // Service: Signature deja una copia del documento firmado en el portal de cada cliente firmante
    // cuando firman varios (copia en servidor + scan, sin bajar ni subir bytes). Requiere file.upload.
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin, ActorType.Service)]
    [RateLimit("cloudstorage.i.upload")]
    [ProducesResponseType<CopiedFileResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Copy(Guid fileId, CopyFileRequest request, CancellationToken ct)
    {
        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        scope = await scopeResolver.ResolveAsync(User, tenantId, actorId, scope, ct);
        var result = await bus.InvokeAsync<Result<CopiedFileResponse>>(
            new CopyFileCommand(tenantId, actorId, scope, fileId, request, AuditContext()),
            ct
        );
        return result.IsSuccess
            ? CreatedAtAction(nameof(GetById), new { fileId = result.Value.FileId }, result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record LegalHoldRequest(string Reason);

    /// <summary>Fase L1.2 — bloquea purge/hard-delete/soft-delete. Platform-only (cloudstorage.legal.manage).</summary>
    [HttpPut("{fileId:guid}/legal-hold")]
    [HasPermission(CloudStoragePermissions.LegalManage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("cloudstorage.g.file_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetLegalHold(Guid fileId, LegalHoldRequest request, CancellationToken ct)
    {
        if (!User.TryGet(out var tenantId, out var actorId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new SetLegalHoldCommand(tenantId, actorId, fileId, request.Reason, AuditContext(), HoldOrigin()),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpDelete("{fileId:guid}/legal-hold")]
    [HasPermission(CloudStoragePermissions.LegalManage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("cloudstorage.g.file_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> LiftLegalHold(Guid fileId, LegalHoldRequest request, CancellationToken ct)
    {
        if (!User.TryGet(out var tenantId, out var actorId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new LiftLegalHoldCommand(tenantId, actorId, fileId, request.Reason, AuditContext(), HoldOrigin()),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // PC-05: el operador de TaxOffix pone y quita holds de TaxOffix; la oficina, los suyos.
    private LegalHoldOrigin HoldOrigin() =>
        User.GetActorType() == ActorType.PlatformAdmin ? LegalHoldOrigin.TaxOffix : LegalHoldOrigin.Firm;

    private RequestAuditContext AuditContext() =>
        new(
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            Request.Headers.UserAgent.ToString(),
            correlation.CorrelationId
        );
}

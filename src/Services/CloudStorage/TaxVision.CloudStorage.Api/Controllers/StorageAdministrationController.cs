using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TaxVision.CloudStorage.Application.Administration;
using Wolverine;

namespace TaxVision.CloudStorage.Api.Controllers;

[ApiController]
[Route("storage")]
[Authorize]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
public sealed class StorageAdministrationController(IMessageBus bus) : ControllerBase
{
    [HttpGet("usage")]
    [HasPermission(CloudStoragePermissions.SettingsManage)]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<StorageUsageResponse>(StatusCodes.Status200OK)]
    // ?breakdown=true suma byCategory y trash (widget Storage); sin él, la respuesta de siempre.
    public async Task<IActionResult> GetUsage([FromQuery] bool breakdown = false, CancellationToken ct = default)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<StorageUsageResponse>>(
            new GetStorageUsageQuery(tenantId, breakdown),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("audit")]
    [HasPermission(CloudStoragePermissions.AuditView)]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<IReadOnlyList<AuditEntryResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAudit(
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50,
        CancellationToken ct = default
    )
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        var result = await bus.InvokeAsync<IReadOnlyList<AuditEntryResponse>>(
            new ListStorageAuditQuery(tenantId, skip, take, ForOffice: User.GetActorType() != ActorType.PlatformAdmin),
            ct
        );
        return Ok(result);
    }

    public sealed record SetPublicSharingPolicyRequest(bool Allow);

    public sealed record SetStorageProviderRequest(
        string? Mode,
        string? ProviderId,
        string? Provider,
        string? BackupFrequency,
        string? BackupTime,
        string? BackupTimeZoneId,
        bool? DeleteCloudCopies = null
    );

    [HttpGet("settings/provider")]
    [HttpGet("settings/policy")]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [HasPermission(CloudStoragePermissions.SettingsManage)]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<StoragePolicyResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStorageProvider(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result<StoragePolicyResponse>>(new GetStoragePolicyQuery(tenantId), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPut("settings/provider")]
    [HttpPut("settings/policy")]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [HasPermission(CloudStoragePermissions.SettingsManage)]
    [RateLimit("cloudstorage.g.settings_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetStorageProvider(SetStorageProviderRequest request, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();
        var mode = request.Mode ?? request.Provider ?? string.Empty;
        var providerId = request.ProviderId ?? "google-drive";
        var result = await bus.InvokeAsync<Result>(
            new SetStorageProviderCommand(
                tenantId,
                mode,
                providerId,
                request.BackupFrequency,
                request.BackupTime,
                request.BackupTimeZoneId,
                HttpContext.GetPlatformOperatorStamp(),
                request.DeleteCloudCopies
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Fase C3 — habilita/deshabilita links Visibility.Public. Deshabilitado por defecto (datos fiscales).</summary>
    [HttpPut("settings/public-sharing")]
    [HasPermission(CloudStoragePermissions.SettingsManage)]
    [RateLimit("cloudstorage.g.settings_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetPublicSharingPolicy(SetPublicSharingPolicyRequest request, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new SetPublicSharingPolicyCommand(tenantId, request.Allow, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Motivo del backfill: en el cuerpo, nunca en la URL.</summary>
    public sealed record BackfillSystemFoldersRequest(string? Reason);

    /// <summary>
    /// Fase 3 — backfill idempotente (una sola vez): coloca en su carpeta de sistema los archivos
    /// historicos que quedaron sin carpeta (guardados M2M antes del fix). Reparación de plataforma: con
    /// <c>tenantId</c> → esa oficina; sin <c>tenantId</c> → todas las que lo necesiten.
    /// <c>dryRun=true</c> (default) solo devuelve la foto sin mutar; <c>dryRun=false</c> aplica.
    /// Reejecutable sin duplicar.
    /// </summary>
    [HttpPost("admin/backfill-system-folders")]
    [AllowActorTypes(ActorType.PlatformAdmin)]
    [HasPermission(PlatformPermissions.OperationsRepair)]
    [RateLimit("cloudstorage.g.settings_manage")]
    [ProducesResponseType<BackfillSystemFoldersReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> BackfillSystemFolders(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] BackfillSystemFoldersRequest? request,
        [FromQuery] Guid? tenantId = null,
        [FromQuery] bool dryRun = true,
        [FromQuery] int batchSize = 200,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<BackfillSystemFoldersReport>>(
            new BackfillSystemFoldersCommand(
                tenantId,
                dryRun,
                batchSize,
                request?.Reason ?? "",
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}

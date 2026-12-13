using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Csv;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Notes.Application.Notes.Exports;
using Wolverine;

namespace TaxVision.Notes.Api.Controllers;

/// <summary>
/// CP-08 (D-45): el TenantAdmin baja en un ZIP las notas de su oficina y la lista de sus adjuntos. Sirve con
/// la oficina activa, bloqueada o cerrada (token de solo exportación). El operador no exporta.
/// </summary>
[ApiController]
[Route("notes/exports")]
[Authorize]
[AllowActorTypes(ActorType.TenantAdmin)]
[DenyPlatformAdmin]
public sealed class NotesExportsController(IMessageBus bus, IUserPermissionsSource permissions) : ControllerBase
{
    // ---------- POST /notes/exports/notes ----------
    [HttpPost("notes")]
    [ClosedTenantExportRoute]
    [HasPermission(NotesPermissions.Read)]
    [RateLimit("notes.i.office_export")]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Notes(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<OfficeDataExport>>(
            new ExportOfficeNotesQuery(
                tenantId,
                userId,
                await permissions.HasPermissionAsync(User, NotesPermissions.ViewAll, ct),
                HttpContext.TraceIdentifier
            ),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        Response.Headers.CacheControl = "no-store";
        var file = OfficeDataExportFile.Write(result.Value, DateTime.UtcNow);
        return File(file.Content, file.ContentType, file.FileName);
    }
}

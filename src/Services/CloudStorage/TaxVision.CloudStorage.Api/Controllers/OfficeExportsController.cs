using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Api.Common;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Exports;
using Wolverine;

namespace TaxVision.CloudStorage.Api.Controllers;

/// <summary>
/// Salida de la oficina (V2-F5-L12): el TenantAdmin baja en un ZIP todos los archivos de su oficina, con la ruta de
/// carpetas y <c>manifest.csv</c>. Sirve con la oficina activa y con el token de solo exportación de una cerrada.
/// La lista y la auditoría van por el bus; los bytes pasan del almacén a la respuesta uno a uno. El operador no
/// exporta. Con <c>?delivery=link</c> devuelve un enlace de un solo uso (5 min) que el navegador abre directo, para
/// que un ZIP grande no pase por su memoria (<see cref="OfficeExportDownloadController"/>).
/// </summary>
[ApiController]
[Route("storage/exports")]
[Authorize]
[AllowActorTypes(ActorType.TenantAdmin)]
[DenyPlatformAdmin]
public sealed class OfficeExportsController(
    IMessageBus bus,
    ICorrelationContext correlation,
    IObjectStorage storage,
    IOptions<CloudStorageOptions> storageOptions,
    IStorageActorScopeResolver scopeResolver,
    ILogger<OfficeExportsController> logger
) : ControllerBase
{
    public const string LinkDelivery = "link";

    private static readonly Error InvalidDelivery = new(
        "Export.InvalidDelivery",
        "Delivery must be 'link' or omitted."
    );

    // ---------- POST /storage/exports/office-files[?delivery=link] ----------
    [HttpPost("office-files")]
    [ClosedTenantExportRoute]
    [HasPermission(CloudStoragePermissions.OfficeExport)]
    [RateLimit("cloudstorage.i.office_export")]
    [Produces("application/zip", "application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<OfficeFilesExportLink>(StatusCodes.Status200OK, "application/json")]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> OfficeFiles([FromQuery] string? delivery, CancellationToken ct)
    {
        var asLink = string.Equals(delivery, LinkDelivery, StringComparison.OrdinalIgnoreCase);
        if (!asLink && !string.IsNullOrEmpty(delivery))
            return BadRequest(InvalidDelivery);

        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        scope = await scopeResolver.ResolveAsync(User, tenantId, actorId, scope, ct);
        var audit = new RequestAuditContext(
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            Request.Headers.UserAgent.ToString(),
            correlation.CorrelationId
        );

        if (asLink)
        {
            var link = await bus.InvokeAsync<Result<OfficeFilesExportLink>>(
                new IssueOfficeFilesExportLinkCommand(tenantId, actorId, scope, audit),
                ct
            );
            if (link.IsFailure)
                return StatusCode(link.Error.ToHttpStatusCode(), link.Error);
            Response.Headers.CacheControl = "no-store";
            return Ok(link.Value);
        }

        var plan = await bus.InvokeAsync<Result<OfficeFilesExportPlan>>(
            new PrepareOfficeFilesExportQuery(tenantId, actorId, scope, audit),
            ct
        );
        if (plan.IsFailure)
            return StatusCode(plan.Error.ToHttpStatusCode(), plan.Error);

        await OfficeFilesZip.WriteResponseAsync(
            Response,
            plan.Value.Entries,
            storage,
            storageOptions.Value.MainBucket,
            logger,
            ct
        );
        return new EmptyResult();
    }
}

using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Api.Common;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Exports;
using Wolverine;

namespace TaxVision.CloudStorage.Api.Controllers;

/// <summary>
/// Canje del enlace de un solo uso del ZIP de la oficina (lo emite <c>POST storage/exports/office-files?delivery=link</c>).
/// Sin token de sesión: el navegador lo abre directo y el ZIP se transmite sin pasar por su memoria. El token opaco es
/// la única credencial; vence a los 5 minutos y se borra al usarse. Desconocido, vencido o usado → 404 sin detalle.
/// </summary>
[ApiController]
[Route("storage/exports/office-files/download")]
[AllowAnonymous]
public sealed class OfficeExportDownloadController(
    IMessageBus bus,
    ICorrelationContext correlation,
    IOfficeFilesExportLinkStore links,
    IObjectStorage storage,
    IOptions<CloudStorageOptions> storageOptions,
    ILogger<OfficeExportDownloadController> logger
) : ControllerBase
{
    public const string RateLimitPolicy = "office-export-download";

    [HttpGet("{token}")]
    [EnableRateLimiting(RateLimitPolicy)]
    [RateLimitExempt(
        "Endpoint anónimo (sin JWT): el evaluador tiered particiona por Tenant/User y fallaría abierto. Lo protege el "
            + "limiter nativo por IP [EnableRateLimiting(\"office-export-download\")] y el token de un solo uso."
    )]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Download(string token, CancellationToken ct)
    {
        if (!OfficeFilesExportLinks.IsWellFormed(token))
            return NotFound();

        var ticket = await links.RedeemAsync(OfficeFilesExportLinks.Hash(token), ct);
        if (ticket is null)
            return NotFound();

        var plan = await bus.InvokeAsync<Result<OfficeFilesExportPlan>>(
            new PrepareOfficeFilesExportQuery(
                ticket.TenantId,
                ticket.ActorId,
                ticket.ToScope(),
                new RequestAuditContext(
                    HttpContext.Connection.RemoteIpAddress?.ToString(),
                    Request.Headers.UserAgent.ToString(),
                    correlation.CorrelationId
                )
            ),
            ct
        );
        if (plan.IsFailure)
            return NotFound();

        // El enlace no debe quedar en el Referer de nada que abra la descarga.
        Response.Headers["Referrer-Policy"] = "no-referrer";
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

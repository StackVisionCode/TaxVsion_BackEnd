using BuildingBlocks.Results;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Customers.Exports;
using Wolverine;

namespace TaxVision.Customer.Api.Controllers;

/// <summary>
/// CP-08 (D-45): descarga del ZIP cifrado con los identificadores fiscales (lo emite <c>POST customers/export/full-tax-ids</c>).
/// Sin token de sesión: el navegador lo abre directo y el token opaco es la credencial. Vale 24 horas y cada descarga
/// queda registrada. Desconocido o vencido responde 404 sin detalle.
/// </summary>
[ApiController]
[Route("customers/exports/directory")]
[AllowAnonymous]
public sealed class FullTaxIdExportDownloadController(IMessageBus bus) : ControllerBase
{
    public const string RateLimitPolicy = "full-tax-id-export-download";

    [HttpGet("{token}")]
    [EnableRateLimiting(RateLimitPolicy)]
    [RateLimitExempt(
        "Endpoint anónimo (sin JWT): el evaluador tiered particiona por Tenant/User y fallaría abierto. Lo protege el "
            + "limiter nativo por IP [EnableRateLimiting(\"full-tax-id-export-download\")] y el token de 256 bits."
    )]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Download(string token, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<FullTaxIdExportFile>>(
            new DownloadFullTaxIdExportCommand(
                token,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                Request.Headers.UserAgent.ToString(),
                HttpContext.TraceIdentifier
            ),
            ct
        );
        if (result.IsFailure)
            return NotFound();

        Response.Headers.CacheControl = "no-store";
        // El enlace no debe quedar en el Referer de nada que abra la descarga.
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return File(result.Value.Content, "application/zip", result.Value.FileName);
    }
}

using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Billing.Application.Abstractions;
using TaxVision.Billing.Application.Invoices.ListClientPaidInvoices;
using Wolverine;

namespace TaxVision.Billing.Api.Controllers;

/// <summary>
/// CP-09: el cliente de una oficina cerrada lista sus facturas cobradas durante el plazo de descarga. El PDF lo baja de
/// CloudStorage con su mismo token. Con la oficina abierta no hay nada aquí.
/// </summary>
[ApiController]
[Route("billing/portal/invoices")]
[Authorize]
[AllowActorTypes(ActorType.CustomerPortal)]
public sealed class ClosedOfficeInvoicesController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [ClosedOfficePortalRoute]
    [HasPermission(CloudStoragePermissions.FileDownload)]
    [RateLimit("billing.f.invoice_read")]
    [ProducesResponseType<IReadOnlyList<ClientPaidInvoice>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetCustomerId(out var customerId))
            return Unauthorized();
        if (!ClosedOfficePortalAccess.IsDownloadOnly(User))
            return NotFound();

        var result = await bus.InvokeAsync<Result<IReadOnlyList<ClientPaidInvoice>>>(
            new ListClientPaidInvoicesQuery(tenantId, customerId),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}

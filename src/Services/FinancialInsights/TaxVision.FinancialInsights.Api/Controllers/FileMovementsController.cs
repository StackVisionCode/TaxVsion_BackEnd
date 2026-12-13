using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.FinancialInsights.Api.Results;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Application.Imports.Commands;
using TaxVision.FinancialInsights.Application.Imports.Queries;
using Wolverine;

namespace TaxVision.FinancialInsights.Api.Controllers;

/// <summary>
/// D-57 (PB-09): movimientos que salieron de un archivo. El CRM los cuenta antes de borrar el archivo y, si la
/// persona lo elige, los borra junto con él.
/// </summary>
[ApiController]
[Authorize]
[Route("financial/files/{fileId:guid}/movements")]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
public sealed class FileMovementsController(IMessageBus bus, IUserPermissionsSource permissions) : ControllerBase
{
    [HttpGet]
    [HasPermission(FinancialInsightsPermissions.View)]
    [RateLimit("financial.f.movement_read")]
    [ProducesResponseType<FileMovementsView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Count(Guid fileId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();
        Response.Headers.CacheControl = "no-store";
        return Ok(
            await bus.InvokeAsync<FileMovementsView>(
                new GetFileMovementsQuery(tenantId, userId, fileId, await CanViewAllCustomers(ct)),
                ct
            )
        );
    }

    [HttpDelete]
    [HasPermission(FinancialInsightsPermissions.MovementsEdit)]
    [RateLimit("financial.i.movement_edit")]
    [ProducesResponseType<FileMovementsView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid fileId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result<FileMovementsView>>(
            new DeleteFileMovementsCommand(tenantId, userId, fileId, await CanViewAllCustomers(ct)),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToFinancialHttpStatusCode(), result.Error);
    }

    private Task<bool> CanViewAllCustomers(CancellationToken ct) =>
        permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
}

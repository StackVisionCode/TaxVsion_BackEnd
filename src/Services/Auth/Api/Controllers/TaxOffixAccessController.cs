using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.Platform.Queries;
using TaxVision.Auth.Domain.Roles;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// F1-10 (PC-03): "TaxOffix access" del CRM. Lo que hicieron los operadores de TaxOffix en la oficina del token,
/// sin notas ni IP (D-21). Lo ven los mismos que reciben el aviso (settings.manage).
/// </summary>
[ApiController]
[Route("auth/taxoffix-access")]
[HasPermission(PermissionCatalog.SettingsManage)]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
public sealed class TaxOffixAccessController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [RateLimit("auth.h.audit_read")]
    [ProducesResponseType<PagedResult<TaxOffixAccessEntryResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int size = 50,
        CancellationToken ct = default
    )
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PagedResult<TaxOffixAccessEntryResponse>>>(
            new ListTaxOffixAccessQuery(tenantId, page, size),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}

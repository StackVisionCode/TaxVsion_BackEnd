using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Api.Controllers;

/// <summary>D-93: un administrador reanuda la copia pausada porque quien la conectó dejó la oficina.</summary>
[ApiController]
[Route("storage/providers/{providerId}/resume")]
[Authorize]
[AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
[HasPermission(CloudStoragePermissions.SettingsManage)]
public sealed class CloudConnectionResumeController(CloudConnectionResumer resumer) : ControllerBase
{
    [HttpPost]
    [RateLimit("cloudstorage.g.settings_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Resume(string providerId, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();
        if (!CloudProviderIds.IsKnown(providerId))
            return NotFound();
        var result = await resumer.ResumeAsync(
            tenantId,
            providerId,
            User.TryGetUserId(out var userId) ? userId : null,
            ct
        );
        if (result.IsSuccess)
            return NoContent();
        return result.Error.Code == CloudConnectionResumer.NotConnected.Code
            ? NotFound(result.Error)
            : Conflict(result.Error);
    }
}

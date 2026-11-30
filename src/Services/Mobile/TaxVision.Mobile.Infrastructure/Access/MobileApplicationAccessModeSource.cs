using BuildingBlocks.ActorTypeAuthorization;
using TaxVision.Mobile.Application.Access;
using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Infrastructure.Access;

/// <summary>El filtro <c>[AllowApplications]</c> de BuildingBlocks lee el mismo interruptor que la puerta de viajes.</summary>
public sealed class MobileApplicationAccessModeSource(IMobileAppAccessModeReader modes) : IApplicationAccessModeSource
{
    public async Task<ApplicationAccessMode> GetModeAsync(CancellationToken ct) =>
        await modes.GetAsync(ct) switch
        {
            MobileAppAccessMode.Enforce => ApplicationAccessMode.Enforce,
            MobileAppAccessMode.Measure => ApplicationAccessMode.Measure,
            _ => ApplicationAccessMode.Off,
        };
}

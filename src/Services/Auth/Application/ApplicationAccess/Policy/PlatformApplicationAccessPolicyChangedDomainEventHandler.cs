using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.ApplicationAccess;

namespace TaxVision.Auth.Application.ApplicationAccess.Policy;

/// <summary>Después del commit, esta instancia deja de usar el modo en caché; las demás, al vencer la caché.</summary>
public static class PlatformApplicationAccessPolicyChangedDomainEventHandler
{
    public static Task Handle(
        PlatformApplicationAccessPolicyChangedDomainEvent changed,
        IApplicationAccessModeReader modes
    )
    {
        modes.Invalidate();
        return Task.CompletedTask;
    }
}

using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Application.Access.Policy;

/// <summary>Después del commit, esta instancia deja de usar el modo en caché; las demás, al vencer la caché.</summary>
public static class MobileAppAccessPolicyChangedDomainEventHandler
{
    public static Task Handle(MobileAppAccessPolicyChangedDomainEvent changed, IMobileAppAccessModeReader modes)
    {
        modes.Invalidate();
        return Task.CompletedTask;
    }
}

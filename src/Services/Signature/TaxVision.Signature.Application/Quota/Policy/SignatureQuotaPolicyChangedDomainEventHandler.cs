using TaxVision.Signature.Domain.Quota;

namespace TaxVision.Signature.Application.Quota.Policy;

/// <summary>Después del commit, esta instancia deja de usar el modo en caché; las demás, al vencer la caché.</summary>
public static class SignatureQuotaPolicyChangedDomainEventHandler
{
    public static Task Handle(SignatureQuotaPolicyChangedDomainEvent changed, ISignatureQuotaModeReader modes)
    {
        modes.Invalidate();
        return Task.CompletedTask;
    }
}

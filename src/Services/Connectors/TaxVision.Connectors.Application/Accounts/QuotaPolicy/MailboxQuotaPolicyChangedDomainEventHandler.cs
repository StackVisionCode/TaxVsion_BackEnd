using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Application.Accounts.QuotaPolicy;

/// <summary>Después del commit, esta instancia deja de usar el modo en caché; las demás, al vencer la caché.</summary>
public static class MailboxQuotaPolicyChangedDomainEventHandler
{
    public static Task Handle(MailboxQuotaPolicyChangedDomainEvent changed, IMailboxQuotaModeReader modes)
    {
        modes.Invalidate();
        return Task.CompletedTask;
    }
}

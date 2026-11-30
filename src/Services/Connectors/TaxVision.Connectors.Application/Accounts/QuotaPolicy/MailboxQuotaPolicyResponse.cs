using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Application.Accounts.QuotaPolicy;

/// <summary><c>GET /connectors/platform/mailbox-quota-policy</c>. Sin cambios guardados, las fechas van vacías.</summary>
public sealed record MailboxQuotaPolicyResponse(string Mode, DateTime? UpdatedAtUtc, Guid? UpdatedBy)
{
    public static MailboxQuotaPolicyResponse From(MailboxQuotaPolicy policy, bool stored) =>
        new(policy.Mode.ToString(), stored ? policy.UpdatedAtUtc : null, stored ? policy.UpdatedBy : null);
}

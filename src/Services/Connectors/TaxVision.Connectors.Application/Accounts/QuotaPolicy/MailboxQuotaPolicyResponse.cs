using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Application.Accounts.QuotaPolicy;

/// <summary><c>GET /connectors/platform/mailbox-quota-policy</c>. Sin cambios guardados, las fechas van vacías.</summary>
/// <param name="AutomatedDailyCap">SCR-PC: correos automáticos al día por buzón (por defecto 500).</param>
public sealed record MailboxQuotaPolicyResponse(
    string Mode,
    DateTime? UpdatedAtUtc,
    Guid? UpdatedBy,
    int AutomatedDailyCap = MailboxQuotaPolicy.DefaultAutomatedDailyCap
)
{
    public static MailboxQuotaPolicyResponse From(MailboxQuotaPolicy policy, bool stored) =>
        new(
            policy.Mode.ToString(),
            stored ? policy.UpdatedAtUtc : null,
            stored ? policy.UpdatedBy : null,
            policy.AutomatedDailyCap
        );
}

using BuildingBlocks.Results;

namespace TaxVision.Connectors.Domain.Accounts;

/// <summary>Errores de la política del tope de buzones (<see cref="MailboxQuotaPolicy"/>).</summary>
public static class MailboxQuotaPolicyErrors
{
    public static readonly Error ReasonRequired = new(
        "MailboxQuotaPolicy.ReasonRequired",
        "A reason is required to change the policy."
    );
    public static readonly Error ReasonTooLong = new(
        "MailboxQuotaPolicy.ReasonTooLong",
        "The reason exceeds the maximum length."
    );
    public static readonly Error ActorRequired = new(
        "MailboxQuotaPolicy.ActorRequired",
        "The platform admin who changes the policy is required."
    );
    public static readonly Error NoChange = new("MailboxQuotaPolicy.NoChange", "The policy already has this mode.");
    public static readonly Error InvalidAutomatedDailyCap = new(
        "MailboxQuotaPolicy.InvalidAutomatedDailyCap",
        "The daily cap of automated emails per mailbox must be between 1 and 10000."
    );
}

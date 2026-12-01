namespace TaxVision.Postmaster.Domain.Sending;

/// <summary>Por qué un correo salió por donde salió (Email activity, 04 §8.2). Se guardan estos textos.</summary>
public static class SenderDecisionReason
{
    public const string SystemOnly = "system_only";
    public const string SystemBranded = "system_branded";
    public const string NoEntitlement = "no_entitlement";
    public const string NoMailbox = "no_mailbox";
    public const string DefaultMailboxMissing = "default_mailbox_missing";
    public const string OfficeMailbox = "office_mailbox";
    public const string MailboxFailed = "mailbox_failed";
    public const string ProviderFailed = "provider_failed";
    public const string OutcomeUnknown = "outcome_unknown";
    public const string OfficeOnly = "office_only";

    /// <summary>Los motivos que «Sent on your behalf» agrupa: salió por el sistema en nombre de la oficina.</summary>
    public static IReadOnlySet<string> OnBehalfOfOffice { get; } =
        new HashSet<string>(StringComparer.Ordinal)
        {
            SystemBranded,
            NoEntitlement,
            NoMailbox,
            DefaultMailboxMissing,
            MailboxFailed,
            ProviderFailed,
        };

    public static IReadOnlySet<string> All { get; } =
        new HashSet<string>(StringComparer.Ordinal)
        {
            SystemOnly,
            SystemBranded,
            NoEntitlement,
            NoMailbox,
            DefaultMailboxMissing,
            OfficeMailbox,
            MailboxFailed,
            ProviderFailed,
            OutcomeUnknown,
            OfficeOnly,
        };

    public static bool IsKnown(string? reason) => reason is not null && All.Contains(reason);
}

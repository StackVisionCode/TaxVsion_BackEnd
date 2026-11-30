namespace TaxVision.Connectors.Application.Accounts.QuotaPolicy;

/// <summary>Un cambio del historial de la política del tope.</summary>
public sealed record MailboxQuotaPolicyChangeItem(
    string Setting,
    string Before,
    string After,
    string Reason,
    Guid ChangedBy,
    DateTime AtUtc
);

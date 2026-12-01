namespace TaxVision.Postmaster.Application.Sending.Queries.ListSentMessages;

/// <param name="Lane">"SystemProvider" o "TenantMailbox".</param>
/// <param name="Status">Uno de <see cref="SentMessageActivityStatus"/>.</param>
/// <param name="SenderPolicy">Política de remitente; null en envíos anteriores a SCR-004.</param>
/// <param name="DecisionReason">Motivo del carril (<c>system_branded</c>, <c>no_mailbox</c>…); null en los anteriores.</param>
public sealed record SentMessageSummaryDto(
    Guid Id,
    string Subject,
    IReadOnlyList<string> Recipients,
    string Lane,
    string Status,
    DateTime QueuedAtUtc,
    DateTime? SentAtUtc,
    DateTime? LastEventAtUtc,
    bool Opened,
    bool Clicked,
    string? SenderPolicy = null,
    string? DecisionReason = null
);

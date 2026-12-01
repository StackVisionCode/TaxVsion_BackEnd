namespace TaxVision.Postmaster.Application.Sending.Queries.GetSenderStatus;

/// <param name="HasEmailModule">La oficina tiene hoy Integrated Email (módulo <c>email</c>; sin proyección, sí).</param>
/// <param name="DefaultMailbox">Buzón por el que salen los automáticos: el elegido o, si hay uno solo, ese. Null si no hay o falta elegir.</param>
/// <param name="NeedsChoice">Hay varios buzones de oficina activos y ninguno elegido.</param>
/// <param name="OfficeMailboxes">Buzones de oficina conectados (nunca los personales).</param>
/// <param name="Last30Days">Envíos de los últimos 30 días por motivo de decisión (<c>office_mailbox</c>, <c>no_mailbox</c>…).</param>
public sealed record SenderStatusDto(
    bool HasEmailModule,
    SenderMailboxDto? DefaultMailbox,
    bool NeedsChoice,
    IReadOnlyList<SenderMailboxDto> OfficeMailboxes,
    IReadOnlyDictionary<string, int> Last30Days
);

/// <param name="Status"><c>Active</c> o <c>Disconnected</c>.</param>
public sealed record SenderMailboxDto(
    Guid AccountId,
    string Address,
    string ProviderCode,
    string Status,
    bool IsDefaultSender
);

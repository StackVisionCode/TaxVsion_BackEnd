namespace TaxVision.Connectors.Application.Accounts;

/// <summary>Foto de una oficina para la conciliación: sus buzones vivos (no desconectados) y sus unidades vivas.</summary>
public sealed record MailboxCapacityTally(
    Guid TenantId,
    IReadOnlyList<Guid> LiveAccountIds,
    IReadOnlyList<MailboxLiveUnit> LiveUnits
);

using BuildingBlocks.Domain;

namespace TaxVision.Wallet.Domain.Wallet.Events;

/// <summary>El reembolso o la disputa de una recarga dejó deuda y el monedero se congeló.</summary>
public sealed record WalletFrozenForNegativeBalanceDomainEvent(
    Guid WalletId,
    Guid TenantId,
    long ShortfallMicros,
    string Currency,
    DateTime OccurredAtUtc
) : IDomainEvent;

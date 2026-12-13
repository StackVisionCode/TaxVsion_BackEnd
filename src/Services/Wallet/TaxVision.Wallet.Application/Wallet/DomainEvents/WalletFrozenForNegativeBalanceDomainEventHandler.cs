using BuildingBlocks.Messaging.WalletIntegrationEvents;
using TaxVision.Wallet.Domain.Wallet.Events;
using Wolverine;

namespace TaxVision.Wallet.Application.Wallet.DomainEvents;

/// <summary>El monedero se congeló por deuda: avisa a la oficina (lo envía Notification). Corre después del commit.</summary>
public static class WalletFrozenForNegativeBalanceDomainEventHandler
{
    public static WalletFrozenIntegrationEvent Handle(
        WalletFrozenForNegativeBalanceDomainEvent frozen,
        Envelope envelope
    ) =>
        new()
        {
            TenantId = frozen.TenantId,
            OccurredOn = frozen.OccurredAtUtc,
            CorrelationId = envelope.CorrelationId ?? string.Empty,
            ShortfallMicros = frozen.ShortfallMicros,
            Currency = frozen.Currency,
        };
}

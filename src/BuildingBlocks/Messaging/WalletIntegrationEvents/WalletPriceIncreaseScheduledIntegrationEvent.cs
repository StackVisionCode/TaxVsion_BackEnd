using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.WalletIntegrationEvents;

/// <summary>
/// PW-15 (D-20): suben precios del Wallet y la oficina se entera antes de que rijan. Sale uno por oficina con monedero.
/// </summary>
[MessageIdentity("wallet.price-increase.scheduled.v1")]
public sealed record WalletPriceIncreaseScheduledIntegrationEvent : IntegrationEvent
{
    public required int PriceBookVersion { get; init; }
    public required DateTime EffectiveFromUtc { get; init; }
    public required IReadOnlyList<WalletPriceIncrease> Increases { get; init; }
}

/// <summary>Un canal que sube, en micros por unidad. <c>CurrentMicros</c> 0 = hoy no se cobra.</summary>
public sealed record WalletPriceIncrease(string Channel, long CurrentMicros, long NewMicros);

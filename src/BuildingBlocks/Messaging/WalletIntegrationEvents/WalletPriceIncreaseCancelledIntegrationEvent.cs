using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.WalletIntegrationEvents;

/// <summary>Una suba ya avisada no se aplicará: otra versión la reemplazó antes de su fecha. Sale uno por oficina con monedero.</summary>
[MessageIdentity("wallet.price-increase.cancelled.v1")]
public sealed record WalletPriceIncreaseCancelledIntegrationEvent : IntegrationEvent
{
    public required int PriceBookVersion { get; init; }

    /// <summary>Día en que iba a empezar la suba.</summary>
    public required DateTime PlannedForUtc { get; init; }

    /// <summary>Lo que paga la oficina en los canales que iban a subir.</summary>
    public required IReadOnlyList<WalletMessagePrice> Prices { get; init; }
}

/// <summary>Precio de un canal, en micros por unidad.</summary>
public sealed record WalletMessagePrice(string Channel, long Micros);

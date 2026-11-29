using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.Pricing;

/// <summary>
/// Algo que la oficina compró con precio guardado: un add-on o un asiento. La vista previa de impacto y la migración de
/// precio tratan igual a los dos.
/// </summary>
public interface IPricedHolding
{
    Guid Id { get; }
    Guid TenantId { get; }
    BillingCycle BillingCycle { get; }

    /// <summary>Unidades que cobra: la cantidad del add-on o 1 por asiento.</summary>
    int Units { get; }

    Money UnitPrice { get; }
    ContractedPrice ContractedPrice { get; }

    /// <summary>Fin del período pagado: de ahí sale la próxima renovación.</summary>
    DateTime? PaidThroughUtc { get; }

    /// <summary>Activo o con un cobro pendiente: el que renueva.</summary>
    bool IsLive { get; }

    Guid? ScheduledPriceMigrationId { get; }

    Result SchedulePriceChange(
        ContractedPrice target,
        DateTime effectiveAtUtc,
        Guid migrationId,
        Guid actorUserId,
        DateTime nowUtc
    );

    Result CancelScheduledPriceChange(Guid migrationId, Guid actorUserId, DateTime nowUtc);
}

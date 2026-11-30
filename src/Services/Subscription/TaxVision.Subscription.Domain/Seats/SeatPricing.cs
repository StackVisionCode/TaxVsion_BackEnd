using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.Seats;

/// <summary>
/// Catálogo GLOBAL de precios de asiento (no por tenant), editable por PlatformAdmin — el equivalente
/// para seats de <c>AddOnDefinition</c>/<c>AddOnPriceTier</c>. Singleton: una sola fila con Id fijo
/// (<see cref="Seed"/>). Resuelve el precio por (tipo, ciclo). Cada precio nuevo de un tipo abre una
/// <see cref="SeatPriceEdition"/>; las compras vigentes conservan su precio en <c>SubscriptionSeat</c>.
/// </summary>
public sealed class SeatPricing : BaseEntity
{
    private readonly List<SeatPriceTier> _priceTiers = [];
    private readonly List<SeatPriceEdition> _priceEditions = [];

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    public IReadOnlyCollection<SeatPriceTier> PriceTiers => _priceTiers;

    /// <summary>Ediciones abiertas en esta unidad de trabajo (el historial completo se lee aparte).</summary>
    public IReadOnlyCollection<SeatPriceEdition> PriceEditions => _priceEditions;

    private SeatPricing() { }

    /// <summary>Crea el catálogo singleton con Id fijo (seed idempotente).</summary>
    public static SeatPricing Seed(Guid id, DateTime nowUtc)
    {
        var pricing = new SeatPricing
        {
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            UpdatedBy = Guid.Empty,
        };
        pricing.Id = id;
        return pricing;
    }

    /// <summary>Añade un tramo de precio (usado por el seed). El tramo debe pertenecer a este catálogo.</summary>
    public Result AddPriceTier(SeatPriceTier tier)
    {
        if (tier.SeatPricingId != Id)
            return Result.Failure(
                new Error("SeatPricing.TierMismatch", "A price tier does not belong to this catalog.")
            );

        _priceTiers.Add(tier);
        return Result.Success();
    }

    /// <summary>Precio unitario del asiento por tipo y ciclo. Falla si no hay tramo configurado.</summary>
    public Result<Money> ResolveUnitPrice(SeatType seatType, BillingCycle billingCycle)
    {
        foreach (var tier in _priceTiers)
        {
            if (tier.SeatType == seatType && tier.BillingCycle == billingCycle)
                return Result.Success(tier.UnitAmount);
        }

        return Result.Failure<Money>(
            new Error("SeatPricing.NoPriceTier", $"No seat price for type {seatType} and cycle {billingCycle}.")
        );
    }

    /// <summary>Fija el precio mensual y anual de un tipo de asiento, sin motivo (lo usan el seed y las pruebas).</summary>
    public Result SetTypePrices(SeatType seatType, Money monthly, Money yearly, Guid actorUserId, DateTime nowUtc)
    {
        var revised = ReviseTypePrices(seatType, monthly, yearly, reason: null, actorUserId, nowUtc);
        return revised.IsFailure ? Result.Failure(revised.Error) : Result.Success();
    }

    /// <summary>
    /// PRC-01: precio nuevo de un tipo = edición nueva e inmutable de ese tipo; los demás tipos no cambian. Las compras
    /// nuevas pagan este precio; las vigentes conservan el suyo hasta una migración de precio. El mismo precio no abre
    /// edición: devuelve <c>false</c>.
    /// </summary>
    public Result<bool> ReviseTypePrices(
        SeatType seatType,
        Money monthly,
        Money yearly,
        string? reason,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var currentMonthly = FindTier(seatType, BillingCycle.Monthly);
        var currentYearly = FindTier(seatType, BillingCycle.Yearly);
        if (currentMonthly?.UnitAmount == monthly && currentYearly?.UnitAmount == yearly)
            return Result.Success(false);

        var edition = SeatPriceEdition.Open(
            Id,
            seatType,
            EditionVersionFor(seatType) + 1,
            monthly,
            yearly,
            reason,
            actorUserId,
            nowUtc
        );
        _priceEditions.Add(edition);
        Upsert(seatType, BillingCycle.Monthly, monthly).BelongTo(edition);
        Upsert(seatType, BillingCycle.Yearly, yearly).BelongTo(edition);
        Touch(actorUserId, nowUtc);
        return Result.Success(true);
    }

    /// <summary>Número de la edición vigente del tipo (0 si todavía no tiene).</summary>
    public int EditionVersionFor(SeatType seatType)
    {
        var version = 0;
        foreach (var tier in _priceTiers)
        {
            if (tier.SeatType == seatType && tier.PriceVersion > version)
                version = tier.PriceVersion;
        }

        return version;
    }

    /// <summary>Lo que guarda una compra: la edición vigente del tipo y sus dos precios.</summary>
    public ContractedPrice ContractedPriceFor(SeatType seatType)
    {
        var monthly = FindTier(seatType, BillingCycle.Monthly);
        var yearly = FindTier(seatType, BillingCycle.Yearly);
        return new ContractedPrice(
            monthly?.PriceEditionId ?? yearly?.PriceEditionId,
            monthly?.UnitAmount,
            yearly?.UnitAmount
        );
    }

    private SeatPriceTier? FindTier(SeatType seatType, BillingCycle billingCycle)
    {
        foreach (var tier in _priceTiers)
        {
            if (tier.SeatType == seatType && tier.BillingCycle == billingCycle)
                return tier;
        }

        return null;
    }

    private SeatPriceTier Upsert(SeatType seatType, BillingCycle billingCycle, Money unitAmount)
    {
        // Copia propia: Money es owned type y EF no comparte una instancia entre filas.
        var amount = Money.Create(unitAmount.Amount, unitAmount.Currency).Value;
        var existing = FindTier(seatType, billingCycle);
        if (existing is not null)
        {
            existing.ChangeAmount(amount);
            return existing;
        }

        var created = SeatPriceTier.Create(Id, seatType, billingCycle, amount).Value;
        _priceTiers.Add(created);
        return created;
    }

    private void Touch(Guid actorUserId, DateTime nowUtc)
    {
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
    }
}

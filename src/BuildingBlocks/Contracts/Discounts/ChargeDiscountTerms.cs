namespace BuildingBlocks.Contracts.Discounts;

/// <summary>
/// El descuento de un cobro como datos, sin idioma: quien imprime el recibo arma la frase en el idioma del lector.
/// <c>Kind</c> es PromoCode | GiftCard | Referral | Discount (dado por la plataforma, sin código). El código va
/// siempre enmascarado. Porcentaje en puntos básicos (2000 = 20 %) o monto fijo con su moneda; ambos opcionales.
/// </summary>
public sealed record ChargeDiscountTerms(
    string Kind,
    string? CodeDisplay = null,
    int? PercentBasisPoints = null,
    long? AmountCents = null,
    string? Currency = null
)
{
    public const string PromoCode = "PromoCode";
    public const string GiftCard = "GiftCard";
    public const string Referral = "Referral";
    public const string Discount = "Discount";
}

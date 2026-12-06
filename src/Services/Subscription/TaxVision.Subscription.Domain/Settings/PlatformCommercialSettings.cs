using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Subscription.Domain.Settings;

/// <summary>
/// V2-F6-L17: topes comerciales de la plataforma, una sola fila sembrada por migración. Máximo de días que el operador
/// puede extender un período y tope del descuento que puede dar ventas.
/// </summary>
public sealed class PlatformCommercialSettings : BaseEntity
{
    public static readonly Guid PlatformId = new("c4000000-0000-0000-0000-000000000017");

    public const int DefaultMaxPeriodExtensionDays = 90;
    public const int DefaultSalesDiscountCapPercent = 20;
    public const int MaxPeriodExtensionDaysCeiling = 366;
    public const string AboveSalesDiscountCapCode = "Subscription.Discount.AboveSalesLimit";

    private PlatformCommercialSettings() { }

    public int MaxPeriodExtensionDays { get; private set; }
    public int SalesDiscountCapPercent { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador de plataforma que cambió el tope.")]
    public Guid UpdatedBy { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static PlatformCommercialSettings Seed(DateTime nowUtc) =>
        new()
        {
            Id = PlatformId,
            MaxPeriodExtensionDays = DefaultMaxPeriodExtensionDays,
            SalesDiscountCapPercent = DefaultSalesDiscountCapPercent,
            UpdatedAtUtc = nowUtc,
        };

    public Result ChangeMaxPeriodExtensionDays(int days, Guid actorUserId, DateTime nowUtc)
    {
        if (days is < 1 or > MaxPeriodExtensionDaysCeiling)
            return Result.Failure(
                new Error(
                    "CommercialSettings.MaxPeriodExtensionDaysOutOfRange",
                    $"The maximum period extension must be between 1 and {MaxPeriodExtensionDaysCeiling} days."
                )
            );

        MaxPeriodExtensionDays = days;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result ChangeSalesDiscountCapPercent(int percent, Guid actorUserId, DateTime nowUtc)
    {
        if (percent is < 0 or > 100)
            return Result.Failure(
                new Error(
                    "CommercialSettings.SalesDiscountCapOutOfRange",
                    "The sales discount cap must be between 0 and 100 percent."
                )
            );

        SalesDiscountCapPercent = percent;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>
    /// V2-F6-L13: ventas da descuentos hasta el tope; por encima solo Finanzas (<paramref name="canExceedCap"/>).
    /// <paramref name="discountBasisPoints"/> null = no se puede medir (monto sin precio base): cuenta como por encima.
    /// </summary>
    public Result EnsureSalesDiscountAllowed(int? discountBasisPoints, bool canExceedCap)
    {
        if (canExceedCap || discountBasisPoints <= SalesDiscountCapPercent * 100)
            return Result.Success();

        return Result.Failure(
            new Error(
                AboveSalesDiscountCapCode,
                $"Discounts above {SalesDiscountCapPercent}% need the pricing approval permission."
            )
        );
    }

    private void Touch(Guid actorUserId, DateTime nowUtc)
    {
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
    }
}

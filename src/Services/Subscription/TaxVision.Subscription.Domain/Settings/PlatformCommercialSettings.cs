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

    // CP-03 (D-12): 30 días de impago y 90 de exportación antes del cierre de la oficina.
    public const int DefaultUnpaidClosureGraceDays = 30;
    public const int DefaultClosureExportWindowDays = 90;
    public const int ClosureDaysCeiling = 366;

    // D-78: la prueba vencida sin pago tiene 30 días para pagar o exportar (avisos a 7 y 1 día).
    public const int DefaultTrialExpiredClosureDays = 30;

    private PlatformCommercialSettings() { }

    public int MaxPeriodExtensionDays { get; private set; }
    public int SalesDiscountCapPercent { get; private set; }

    /// <summary>Días sin pagar tras los que empieza la ventana de exportación.</summary>
    public int UnpaidClosureGraceDays { get; private set; } = DefaultUnpaidClosureGraceDays;

    /// <summary>Días con exportación disponible antes de cerrar la oficina.</summary>
    public int ClosureExportWindowDays { get; private set; } = DefaultClosureExportWindowDays;

    /// <summary>Días para pagar o exportar desde que venció la prueba sin pago.</summary>
    public int TrialExpiredClosureDays { get; private set; } = DefaultTrialExpiredClosureDays;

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
            UnpaidClosureGraceDays = DefaultUnpaidClosureGraceDays,
            ClosureExportWindowDays = DefaultClosureExportWindowDays,
            TrialExpiredClosureDays = DefaultTrialExpiredClosureDays,
            UpdatedAtUtc = nowUtc,
        };

    /// <summary>CP-03 y D-78: plazos del cierre de una oficina que canceló, dejó de pagar o no pagó tras la prueba.</summary>
    public Result ChangeOfficeClosureWindow(
        int unpaidGraceDays,
        int exportWindowDays,
        int trialExpiredDays,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        // Cada ventana debe dejar lugar a su primer aviso (30 días antes del cierre; 7 en la prueba vencida).
        if (
            unpaidGraceDays is < 1 or > ClosureDaysCeiling
            || exportWindowDays is < 30 or > ClosureDaysCeiling
            || trialExpiredDays is < 7 or > ClosureDaysCeiling
        )
            return Result.Failure(
                new Error(
                    "CommercialSettings.OfficeClosureWindowOutOfRange",
                    $"Unpaid days must be between 1 and {ClosureDaysCeiling}; the export window between 30 and {ClosureDaysCeiling} days; the expired trial window between 7 and {ClosureDaysCeiling} days."
                )
            );

        UnpaidClosureGraceDays = unpaidGraceDays;
        ClosureExportWindowDays = exportWindowDays;
        TrialExpiredClosureDays = trialExpiredDays;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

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

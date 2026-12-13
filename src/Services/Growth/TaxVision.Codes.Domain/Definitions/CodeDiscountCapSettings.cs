using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Codes.Domain.Definitions;

/// <summary>
/// Tope de descuento de los códigos (fila única de la plataforma, sin oficina). Por encima del tope, la regla
/// necesita la aprobación de Finanzas (D-38).
/// </summary>
public sealed class CodeDiscountCapSettings : BaseEntity
{
    public static readonly Guid SingletonId = new("e3fbf907-4a9e-4224-a3ea-c93fd3965cf9");

    /// <summary>50 %: decisión del dueño (D-38).</summary>
    public const int DefaultMaxPercentageBasisPoints = 5_000;

    /// <summary>100 USD: tope inicial del descuento de monto fijo.</summary>
    public const long DefaultMaxFixedAmountCents = 10_000;

    /// <summary>100 000 USD: techo de lo que se puede poner como tope de monto fijo.</summary>
    public const long MaxFixedAmountCentsLimit = 10_000_000;

    private CodeDiscountCapSettings() { }

    public int MaxPercentageBasisPoints { get; private set; }

    /// <summary>En centavos de la moneda del código (hoy solo USD).</summary>
    public long MaxFixedAmountCents { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que cambió el tope; vacío = semilla.")]
    public Guid UpdatedByUserId { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Semilla de la migración y respaldo si falta la fila.</summary>
    public static CodeDiscountCapSettings Defaults() =>
        new()
        {
            Id = SingletonId,
            MaxPercentageBasisPoints = DefaultMaxPercentageBasisPoints,
            MaxFixedAmountCents = DefaultMaxFixedAmountCents,
            UpdatedByUserId = Guid.Empty,
            UpdatedAtUtc = DateTime.UnixEpoch,
        };

    public Result Update(int maxPercentageBasisPoints, long maxFixedAmountCents, Guid actorUserId, DateTime nowUtc)
    {
        if (actorUserId == Guid.Empty)
            return Result.Failure(CodeDiscountCapErrors.InvalidActor);

        if (
            maxPercentageBasisPoints is < 1 or > ValueObjects.PercentageBasisPoints.Maximum
            || maxFixedAmountCents is < 1 or > MaxFixedAmountCentsLimit
        )
            return Result.Failure(CodeDiscountCapErrors.OutOfRange);

        MaxPercentageBasisPoints = maxPercentageBasisPoints;
        MaxFixedAmountCents = maxFixedAmountCents;
        UpdatedByUserId = actorUserId;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>El beneficio pasa el tope; los beneficios que no son dinero no cuentan.</summary>
    public bool IsExceededBy(CodeBenefit benefit) =>
        benefit.Type switch
        {
            CodeBenefitType.Percentage => benefit.Percentage!.Value > MaxPercentageBasisPoints,
            CodeBenefitType.FixedAmount => benefit.FixedAmount!.AmountCents > MaxFixedAmountCents,
            _ => false,
        };
}

public static class CodeDiscountCapErrors
{
    public static readonly Error OutOfRange = new(
        "Codes.DiscountCap.OutOfRange",
        "The percentage cap must be between 0.01% and 100%, and the fixed cap between $0.01 and $100,000."
    );

    public static readonly Error InvalidActor = new("Codes.DiscountCap.InvalidActor", "ActorUserId is required.");

    public static readonly Error ApprovalRequired = new(
        "Codes.CodeRuleVersion.DiscountApprovalRequired",
        "A discount above the cap needs Finance approval."
    );

    public static readonly Error LiveRuleApprovalRequired = new(
        "Codes.CodeDefinition.LiveRuleApprovalRequired",
        "Changing the rule of an active or paused code needs Finance approval."
    );
}

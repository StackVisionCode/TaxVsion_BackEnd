using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Mobile.Domain.Trips;

/// <summary>
/// Regla de toda la plataforma para el kilometraje (una sola fila, sin oficina): cuántos años se conserva como mínimo
/// el recorrido GPS. La cambia un operador desde la consola, con motivo e historial.
/// </summary>
public sealed class MileagePolicy
{
    public const int DefaultMinimumYears = 7;
    public const int LowestMinimumYears = 3;
    public const int HighestMinimumYears = 10;
    public const int MaxReasonLength = 500;

    public static readonly Guid GlobalId = new("3f0a7d58-91c4-4e6b-a2d3-00000000b7c2");

    private readonly List<MileagePolicyChange> _changes = [];

    private MileagePolicy() { }

    public Guid Id { get; private set; }
    public int MinimumRetentionYears { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }
    public byte[] Version { get; private set; } = [];
    public IReadOnlyCollection<MileagePolicyChange> Changes => _changes.AsReadOnly();

    public static MileagePolicy CreateDefault(DateTime nowUtc) =>
        new()
        {
            Id = GlobalId,
            MinimumRetentionYears = DefaultMinimumYears,
            UpdatedAtUtc = nowUtc,
        };

    /// <summary>Años a días, contando los bisiestos y redondeando hacia arriba.</summary>
    public static int DaysFor(int years) => (int)Math.Ceiling(years * 365.25);

    public Result ChangeMinimumRetention(int years, string? reason, Guid actorUserId, DateTime nowUtc)
    {
        if (years is < LowestMinimumYears or > HighestMinimumYears)
            return Result.Failure(MileagePolicyErrors.InvalidYears);
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > MaxReasonLength)
            return Result.Failure(MileagePolicyErrors.InvalidReason);
        if (actorUserId == Guid.Empty)
            return Result.Failure(MileagePolicyErrors.ActorRequired);
        if (years == MinimumRetentionYears)
            return Result.Failure(MileagePolicyErrors.NoChange);
        _changes.Add(MileagePolicyChange.Record(Id, MinimumRetentionYears, years, reason.Trim(), actorUserId, nowUtc));
        MinimumRetentionYears = years;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        return Result.Success();
    }
}

/// <summary>Un cambio del plazo mínimo: antes, después, por qué, quién y cuándo.</summary>
public sealed class MileagePolicyChange
{
    private MileagePolicyChange() { }

    public Guid Id { get; private set; }
    public Guid PolicyId { get; private set; }
    public int YearsBefore { get; private set; }
    public int YearsAfter { get; private set; }
    public string Reason { get; private set; } = string.Empty;

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que hizo el cambio; auditoría.")]
    public Guid ChangedBy { get; private set; }
    public DateTime AtUtc { get; private set; }

    internal static MileagePolicyChange Record(
        Guid policyId,
        int before,
        int after,
        string reason,
        Guid changedBy,
        DateTime atUtc
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            PolicyId = policyId,
            YearsBefore = before,
            YearsAfter = after,
            Reason = reason,
            ChangedBy = changedBy,
            AtUtc = atUtc,
        };
}

public static class MileagePolicyErrors
{
    public static readonly Error InvalidYears = new(
        "MileagePolicy.InvalidYears",
        "The minimum must be between 3 and 10 years."
    );
    public static readonly Error InvalidReason = new(
        "MileagePolicy.InvalidReason",
        "A reason of at most 500 characters is required."
    );
    public static readonly Error ActorRequired = new(
        "MileagePolicy.ActorRequired",
        "The operator who makes the change is required."
    );
    public static readonly Error NoChange = new("MileagePolicy.NoChange", "The minimum already has this value.");
}

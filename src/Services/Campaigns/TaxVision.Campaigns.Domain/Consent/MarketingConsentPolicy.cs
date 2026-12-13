using System.Globalization;
using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.Consent;

/// <summary>
/// CA-03/CA-04 (D-74): reglas de consentimiento y horario del marketing de toda la plataforma (una sola fila). Las
/// cambia PlatformAdmin con motivo y queda historial. Tienen topes legales: solo se pueden endurecer, nunca salir de
/// la TCPA (8:00–21:00 hora del destinatario), y la prueba para SMS no se puede apagar.
/// </summary>
public sealed class MarketingConsentPolicy : TenantlessAggregateRoot
{
    public const int MaxReasonLength = 500;

    /// <summary>Id de la única fila.</summary>
    public static readonly Guid GlobalId = new("c0a5e47a-7c3a-4d2e-9b1e-0000000c0a5e");

    private readonly List<MarketingConsentPolicyChange> _changes = [];

    private MarketingConsentPolicy() { }

    public bool SmsProofRequired { get; private set; }
    public TimeOnly SmsWindowOpens { get; private set; }
    public TimeOnly SmsWindowCloses { get; private set; }
    public TimeOnly FallbackWindowOpens { get; private set; }
    public TimeOnly FallbackWindowCloses { get; private set; }
    public int PurgedProofRetentionYears { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    /// <summary>Concurrencia optimista: si dos admins guardan a la vez, el segundo recibe un conflicto.</summary>
    public byte[] Version { get; private set; } = [];

    public IReadOnlyCollection<MarketingConsentPolicyChange> Changes => _changes.AsReadOnly();

    public MarketingConsentRules Rules =>
        new(
            SmsProofRequired,
            SmsWindowOpens,
            SmsWindowCloses,
            FallbackWindowOpens,
            FallbackWindowCloses,
            PurgedProofRetentionYears
        );

    public static MarketingConsentPolicy CreateDefault(DateTime nowUtc)
    {
        var rules = MarketingConsentRules.Default;
        return new()
        {
            Id = GlobalId,
            SmsProofRequired = true,
            SmsWindowOpens = rules.SmsWindowOpens,
            SmsWindowCloses = rules.SmsWindowCloses,
            FallbackWindowOpens = rules.FallbackWindowOpens,
            FallbackWindowCloses = rules.FallbackWindowCloses,
            PurgedProofRetentionYears = rules.PurgedProofRetentionYears,
            UpdatedAtUtc = nowUtc,
            UpdatedBy = Guid.Empty,
        };
    }

    /// <summary>Motivo y actor obligatorios en todo cambio; se comprueba antes de tocar la política.</summary>
    public static Result ValidateChange(string? reason, Guid actorUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(MarketingConsentPolicyErrors.ReasonRequired);
        if (reason.Trim().Length > MaxReasonLength)
            return Result.Failure(MarketingConsentPolicyErrors.ReasonTooLong);
        return actorUserId == Guid.Empty
            ? Result.Failure(MarketingConsentPolicyErrors.ActorRequired)
            : Result.Success();
    }

    /// <summary>La prueba para SMS no se puede apagar (TCPA).</summary>
    public static Result ValidateSmsProofRequired(bool required) =>
        required ? Result.Success() : Result.Failure(MarketingConsentPolicyErrors.SmsProofCannotBeDisabled);

    public Result ChangeSmsWindow(TimeOnly opens, TimeOnly closes, string reason, Guid actorUserId, DateTime nowUtc)
    {
        var valid = MarketingConsentRules.ValidateSmsWindow(opens, closes);
        if (valid.IsFailure)
            return valid;
        return Apply(
            "SmsWindow",
            Format(SmsWindowOpens, SmsWindowCloses),
            Format(opens, closes),
            SmsWindowOpens == opens && SmsWindowCloses == closes,
            reason,
            actorUserId,
            nowUtc,
            () => (SmsWindowOpens, SmsWindowCloses) = (opens, closes)
        );
    }

    public Result ChangeFallbackWindow(
        TimeOnly opens,
        TimeOnly closes,
        string reason,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var valid = MarketingConsentRules.ValidateFallbackWindow(opens, closes);
        if (valid.IsFailure)
            return valid;
        return Apply(
            "FallbackWindow",
            Format(FallbackWindowOpens, FallbackWindowCloses),
            Format(opens, closes),
            FallbackWindowOpens == opens && FallbackWindowCloses == closes,
            reason,
            actorUserId,
            nowUtc,
            () => (FallbackWindowOpens, FallbackWindowCloses) = (opens, closes)
        );
    }

    /// <summary>D-79: años que se guarda la prueba de consentimiento después de purgar la oficina.</summary>
    public Result ChangePurgedProofRetention(int years, string reason, Guid actorUserId, DateTime nowUtc)
    {
        var valid = MarketingConsentRules.ValidatePurgedProofRetention(years);
        if (valid.IsFailure)
            return valid;
        return Apply(
            "PurgedProofRetentionYears",
            PurgedProofRetentionYears.ToString(CultureInfo.InvariantCulture),
            years.ToString(CultureInfo.InvariantCulture),
            PurgedProofRetentionYears == years,
            reason,
            actorUserId,
            nowUtc,
            () => PurgedProofRetentionYears = years
        );
    }

    private static string Format(TimeOnly opens, TimeOnly closes) => $"{opens:HH\\:mm}-{closes:HH\\:mm}";

    // Un solo camino para todo cambio: valida, aplica y deja historial.
    private Result Apply(
        string setting,
        string before,
        string after,
        bool unchanged,
        string reason,
        Guid actorUserId,
        DateTime nowUtc,
        Action change
    )
    {
        var valid = ValidateChange(reason, actorUserId);
        if (valid.IsFailure)
            return valid;
        if (unchanged)
            return Result.Failure(MarketingConsentPolicyErrors.NoChange);

        change();
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        _changes.Add(
            MarketingConsentPolicyChange.Record(Id, setting, before, after, reason.Trim(), actorUserId, nowUtc)
        );
        return Result.Success();
    }
}

/// <summary>Un cambio de la política (auditoría): qué valor, antes y después, por qué, quién y cuándo.</summary>
public sealed class MarketingConsentPolicyChange
{
    private MarketingConsentPolicyChange() { }

    public Guid Id { get; private set; }
    public Guid PolicyId { get; private set; }
    public string Setting { get; private set; } = default!;
    public string Before { get; private set; } = default!;
    public string After { get; private set; } = default!;
    public string Reason { get; private set; } = default!;

    [UserReference(UserReferenceKind.Provenance, Note = "PlatformAdmin que hizo el cambio; auditoría.")]
    public Guid ChangedBy { get; private set; }
    public DateTime AtUtc { get; private set; }

    internal static MarketingConsentPolicyChange Record(
        Guid policyId,
        string setting,
        string before,
        string after,
        string reason,
        Guid changedBy,
        DateTime atUtc
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            PolicyId = policyId,
            Setting = setting,
            Before = before,
            After = after,
            Reason = reason,
            ChangedBy = changedBy,
            AtUtc = atUtc,
        };
}

public static class MarketingConsentPolicyErrors
{
    public static readonly Error ReasonRequired = new(
        "MarketingConsentPolicy.ReasonRequired",
        "A reason is required to change the policy."
    );

    public static readonly Error ReasonTooLong = new(
        "MarketingConsentPolicy.ReasonTooLong",
        "The reason exceeds the maximum length."
    );

    public static readonly Error ActorRequired = new(
        "MarketingConsentPolicy.ActorRequired",
        "The platform admin who changes the policy is required."
    );

    public static readonly Error NoChange = new(
        "MarketingConsentPolicy.NoChange",
        "The policy already has these values."
    );

    public static readonly Error SmsProofCannotBeDisabled = new(
        "MarketingConsentPolicy.SmsProofCannotBeDisabled",
        "Consent proof for marketing SMS is required by law and can't be turned off."
    );

    public static readonly Error SmsWindowOutsideLaw = new Error(
        "MarketingConsentPolicy.SmsWindowOutsideLaw",
        "Marketing SMS hours must stay between 8:00 AM and 9:00 PM in the recipient's time zone."
    ).WithParams(("opens", "08:00"), ("closes", "21:00"));

    public static readonly Error FallbackWindowOutsideLaw = new Error(
        "MarketingConsentPolicy.FallbackWindowOutsideLaw",
        "The fallback hours must stay between 2:00 PM and 9:00 PM Eastern so they are legal in every US time zone."
    ).WithParams(("opens", "14:00"), ("closes", "21:00"));

    public static readonly Error PurgedProofRetentionOutOfRange = new Error(
        "MarketingConsentPolicy.PurgedProofRetentionOutOfRange",
        "Consent proof of a closed office must be kept between 4 and 10 years."
    ).WithParams(
        ("min", MarketingConsentRules.MinPurgedProofRetentionYears.ToString(CultureInfo.InvariantCulture)),
        ("max", MarketingConsentRules.MaxPurgedProofRetentionYears.ToString(CultureInfo.InvariantCulture))
    );

    public static readonly Error WindowInverted = new(
        "MarketingConsentPolicy.WindowInverted",
        "The start time must be earlier than the end time."
    );
}

using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Subscription.Domain.Catalog;

/// <summary>Disponibilidad de una capacidad del catálogo para toda la plataforma.</summary>
public enum CapabilityStatus
{
    Available,
    ComingSoon,
}

/// <summary>
/// Interruptor de una capacidad (clave de feature o módulo) para toda la plataforma. En pausa ("Coming soon") no
/// funciona para nadie, no se vende y los add-ons que solo la dan no se cobran. Una fila por clave que alguna vez se
/// pausó; sin fila, la capacidad está disponible.
/// </summary>
public sealed class CapabilityAvailability : BaseEntity
{
    public const int MaxKeyLength = 128;
    public const int MaxReasonLength = CatalogAuditEntry.MaxReasonLength;
    public const string AlreadyPausedCode = "Capability.AlreadyPaused";
    public const string NotPausedCode = "Capability.NotPaused";

    private CapabilityAvailability() { }

    public string Key { get; private set; } = default!;
    public CapabilityStatus Status { get; private set; }
    public DateTime? PausedAtUtc { get; private set; }

    /// <summary>Motivo del último cambio.</summary>
    public string? Reason { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador de plataforma que pausó o reanudó la capacidad.")]
    public Guid UpdatedBy { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public bool IsPaused => Status == CapabilityStatus.ComingSoon;

    public static Result<CapabilityAvailability> PauseNew(string key, string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Trim().Length > MaxKeyLength)
            return Result.Failure<CapabilityAvailability>(
                new Error("Capability.InvalidKey", "The capability key is required.")
            );

        var capability = new CapabilityAvailability { Key = key.Trim(), Status = CapabilityStatus.Available };
        var paused = capability.Pause(reason, actorUserId, nowUtc);
        return paused.IsFailure ? Result.Failure<CapabilityAvailability>(paused.Error) : Result.Success(capability);
    }

    public Result Pause(string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (IsPaused)
            return Result.Failure(new Error(AlreadyPausedCode, "The capability is already paused."));

        Status = CapabilityStatus.ComingSoon;
        PausedAtUtc = nowUtc;
        Touch(reason, actorUserId, nowUtc);
        return Result.Success();
    }

    public Result Resume(string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (!IsPaused)
            return Result.Failure(new Error(NotPausedCode, "The capability is not paused."));

        Status = CapabilityStatus.Available;
        PausedAtUtc = null;
        Touch(reason, actorUserId, nowUtc);
        return Result.Success();
    }

    private void Touch(string reason, Guid actorUserId, DateTime nowUtc)
    {
        var trimmed = reason.Trim();
        Reason = trimmed.Length > MaxReasonLength ? trimmed[..MaxReasonLength] : trimmed;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
    }
}

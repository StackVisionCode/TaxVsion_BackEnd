using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;

namespace TaxVision.Auth.Domain.Users;

/// <summary>
/// Cuenta de emergencia (SEC-04): un operador de plataforma con marca, caducidad corta y revisión posterior de otra
/// persona. La marca solo nace con <see cref="RegisterBreakGlass"/>; un operador normal nunca la recibe.
/// </summary>
public sealed partial class User
{
    public static readonly TimeSpan BreakGlassMaxLifetime = TimeSpan.FromHours(4);
    public static readonly TimeSpan BreakGlassReviewWindow = TimeSpan.FromHours(24);

    public bool IsBreakGlass { get; private set; }
    public DateTime? BreakGlassActivatedAtUtc { get; private set; }
    public DateTime? BreakGlassExpiresAtUtc { get; private set; }
    public DateTime? BreakGlassReviewedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que revisó la cuenta de emergencia: historia.")]
    public Guid? BreakGlassReviewedByUserId { get; private set; }

    /// <summary>Aviso único de revisión vencida.</summary>
    public DateTime? BreakGlassReviewOverdueNotifiedAtUtc { get; private set; }

    public static Result<User> RegisterBreakGlass(
        string name,
        string lastName,
        string email,
        string passwordHash,
        DateTime nowUtc,
        TimeSpan lifetime
    )
    {
        if (!IsValidBreakGlassLifetime(lifetime))
            return Result.Failure<User>(BreakGlassErrors.Lifetime);

        var registered = Register(PlatformTenant.Id, name, lastName, email, passwordHash, UserActorType.PlatformAdmin);
        if (registered.IsSuccess)
            registered.Value.StartBreakGlass(nowUtc, lifetime);
        return registered;
    }

    /// <summary>Vuelve a abrir una cuenta de emergencia anterior ya cerrada, con ventana y revisión nuevas.</summary>
    public Result ReactivateBreakGlass(DateTime nowUtc, TimeSpan lifetime)
    {
        if (!IsBreakGlass)
            return Result.Failure(BreakGlassErrors.NotBreakGlass);
        if (IsActive)
            return Result.Failure(BreakGlassErrors.StillActive);
        if (!IsValidBreakGlassLifetime(lifetime))
            return Result.Failure(BreakGlassErrors.Lifetime);

        var reactivated = Reactivate(nowUtc);
        if (reactivated.IsFailure)
            return reactivated;

        StartBreakGlass(nowUtc, lifetime);
        return Result.Success();
    }

    /// <summary>Cierra la cuenta al vencer. No consulta Owners: la caducidad nunca se salta.</summary>
    public Result ExpireBreakGlass(DateTime nowUtc)
    {
        if (!IsBreakGlass)
            return Result.Failure(BreakGlassErrors.NotBreakGlass);
        if (!IsActive)
            return Result.Failure(BreakGlassErrors.NotActive);
        if (BreakGlassExpiresAtUtc > nowUtc)
            return Result.Failure(BreakGlassErrors.NotExpired);

        MarkDeactivated(nowUtc, UserDeactivationReason.BreakGlassExpired);
        return Result.Success();
    }

    /// <summary>Revisión de la activación por otra persona (DV2-05). Una por activación.</summary>
    public Result RecordBreakGlassReview(Guid reviewerUserId, DateTime nowUtc)
    {
        if (!IsBreakGlass)
            return Result.Failure(BreakGlassErrors.NotBreakGlass);
        if (reviewerUserId == Guid.Empty)
            return Result.Failure(BreakGlassErrors.ReviewerRequired);
        if (reviewerUserId == Id)
            return Result.Failure(BreakGlassErrors.ReviewerMustDiffer);
        if (BreakGlassReviewedAtUtc is not null)
            return Result.Failure(BreakGlassErrors.AlreadyReviewed);

        BreakGlassReviewedAtUtc = nowUtc;
        BreakGlassReviewedByUserId = reviewerUserId;
        return Result.Success();
    }

    public bool IsBreakGlassReviewOverdue(DateTime nowUtc) =>
        IsBreakGlass
        && BreakGlassReviewedAtUtc is null
        && BreakGlassReviewOverdueNotifiedAtUtc is null
        && BreakGlassActivatedAtUtc + BreakGlassReviewWindow <= nowUtc;

    public Result MarkBreakGlassReviewOverdueNotified(DateTime nowUtc)
    {
        if (!IsBreakGlassReviewOverdue(nowUtc))
            return Result.Failure(BreakGlassErrors.ReviewNotOverdue);

        BreakGlassReviewOverdueNotifiedAtUtc = nowUtc;
        return Result.Success();
    }

    private static bool IsValidBreakGlassLifetime(TimeSpan lifetime) =>
        lifetime > TimeSpan.Zero && lifetime <= BreakGlassMaxLifetime;

    private void StartBreakGlass(DateTime nowUtc, TimeSpan lifetime)
    {
        IsBreakGlass = true;
        BreakGlassActivatedAtUtc = nowUtc;
        BreakGlassExpiresAtUtc = nowUtc + lifetime;
        BreakGlassReviewedAtUtc = null;
        BreakGlassReviewedByUserId = null;
        BreakGlassReviewOverdueNotifiedAtUtc = null;
    }
}

public static class BreakGlassErrors
{
    public static readonly Error Lifetime = new(
        "BreakGlass.Lifetime",
        "Emergency access must last more than zero and at most four hours."
    );

    public static readonly Error NotBreakGlass = new(
        "BreakGlass.NotBreakGlass",
        "This operator is not an emergency access account."
    );

    public static readonly Error StillActive = new(
        "BreakGlass.StillActive",
        "The emergency access account is still active."
    );

    public static readonly Error NotActive = new(
        "BreakGlass.NotActive",
        "The emergency access account is already inactive."
    );

    public static readonly Error NotExpired = new(
        "BreakGlass.NotExpired",
        "The emergency access account has not expired yet."
    );

    public static readonly Error ReviewerRequired = new("BreakGlass.ReviewerRequired", "The reviewer is required.");

    public static readonly Error ReviewerMustDiffer = new(
        "BreakGlass.ReviewerMustDiffer",
        "The review must be done by someone other than the emergency access account."
    );

    public static readonly Error AlreadyReviewed = new(
        "BreakGlass.AlreadyReviewed",
        "This emergency access activation was already reviewed."
    );

    public static readonly Error ReviewNotOverdue = new(
        "BreakGlass.ReviewNotOverdue",
        "The review of this emergency access account is not overdue."
    );
}

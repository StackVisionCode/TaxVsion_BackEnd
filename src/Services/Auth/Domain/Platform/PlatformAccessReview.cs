using BuildingBlocks.Domain;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;

namespace TaxVision.Auth.Domain.Platform;

/// <summary>Decisión sobre el acceso de un operador. Retirar solo deja constancia; desactivar es otra acción.</summary>
public enum AccessReviewDecision
{
    Keep = 1,
    Revoke = 2,
}

public sealed record AccessReviewDecisionInput(Guid UserId, AccessReviewDecision Decision, string? Note);

/// <summary>
/// Revisión trimestral de accesos (D NR-13, P-SEC-23): quién revisó, cuándo, el motivo y una decisión por cada operador
/// activo de plataforma en ese momento. Se registra entera de una vez, no cambia y no se borra.
/// </summary>
public sealed class PlatformAccessReview : AggregateRoot
{
    public const int MaxNoteLength = 500;

    private readonly List<PlatformAccessReviewDecision> _decisions = [];

    private PlatformAccessReview() { }

    [UserReference(UserReferenceKind.Provenance, Note = "PlatformAdmin que hizo la revisión de accesos; evidencia.")]
    public Guid ReviewedByUserId { get; private set; }

    public DateTime ReviewedAtUtc { get; private set; }
    public string Reason { get; private set; } = default!;
    public int KeepCount { get; private set; }
    public int RevokeCount { get; private set; }

    public IReadOnlyList<PlatformAccessReviewDecision> Decisions => _decisions;

    /// <param name="reviewerMayReview">El revisor tiene el permiso por sus roles (lo resuelve el caso de uso).</param>
    /// <param name="activeOperatorIds">Operadores activos de plataforma al momento de la revisión.</param>
    public static Result<PlatformAccessReview> Record(
        Guid reviewerUserId,
        bool reviewerMayReview,
        IReadOnlyCollection<Guid> activeOperatorIds,
        IReadOnlyList<AccessReviewDecisionInput>? decisions,
        string? reason,
        DateTime now
    )
    {
        if (reviewerUserId == Guid.Empty)
            return Result.Failure<PlatformAccessReview>(PlatformAccessReviewErrors.ReviewerRequired);
        if (!reviewerMayReview)
            return Result.Failure<PlatformAccessReview>(PlatformAccessReviewErrors.ReviewerNotAllowed);
        var parsed = PlatformReason.Create(reason);
        if (parsed.IsFailure)
            return Result.Failure<PlatformAccessReview>(parsed.Error);

        var inputs = decisions ?? [];
        if (activeOperatorIds.Count == 0 || inputs.Count == 0)
            return Result.Failure<PlatformAccessReview>(PlatformAccessReviewErrors.DecisionsRequired);

        var active = activeOperatorIds.ToHashSet();
        var seen = new HashSet<Guid>();
        foreach (var input in inputs)
        {
            if (!active.Contains(input.UserId))
                return Result.Failure<PlatformAccessReview>(PlatformAccessReviewErrors.UnknownOperator);
            if (!seen.Add(input.UserId))
                return Result.Failure<PlatformAccessReview>(PlatformAccessReviewErrors.DuplicateDecision);
            if (!Enum.IsDefined(input.Decision))
                return Result.Failure<PlatformAccessReview>(PlatformAccessReviewErrors.InvalidDecision);
            if (input.Note?.Trim().Length > MaxNoteLength)
                return Result.Failure<PlatformAccessReview>(PlatformAccessReviewErrors.NoteTooLong);
        }
        // Una decisión por cada operador activo: sin huecos.
        if (seen.Count != active.Count)
            return Result.Failure<PlatformAccessReview>(PlatformAccessReviewErrors.DecisionsIncomplete);

        var review = new PlatformAccessReview
        {
            ReviewedByUserId = reviewerUserId,
            ReviewedAtUtc = now,
            Reason = parsed.Value.Value,
            KeepCount = inputs.Count(input => input.Decision == AccessReviewDecision.Keep),
            RevokeCount = inputs.Count(input => input.Decision == AccessReviewDecision.Revoke),
        };
        review.SetTenant(PlatformTenant.Id);
        foreach (var input in inputs)
            review._decisions.Add(
                PlatformAccessReviewDecision.Create(
                    review.Id,
                    input.UserId,
                    input.Decision,
                    string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim()
                )
            );
        return Result.Success(review);
    }
}

/// <summary>Decisión de la revisión sobre un operador. Solo la crea la raíz; no cambia.</summary>
public sealed class PlatformAccessReviewDecision : TenantEntity
{
    private PlatformAccessReviewDecision() { }

    public Guid ReviewId { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador revisado; evidencia de la revisión de accesos.")]
    public Guid UserId { get; private set; }

    public AccessReviewDecision Decision { get; private set; }
    public string? Note { get; private set; }

    internal static PlatformAccessReviewDecision Create(
        Guid reviewId,
        Guid userId,
        AccessReviewDecision decision,
        string? note
    )
    {
        var row = new PlatformAccessReviewDecision
        {
            ReviewId = reviewId,
            UserId = userId,
            Decision = decision,
            Note = note,
        };
        row.SetTenant(PlatformTenant.Id);
        return row;
    }
}

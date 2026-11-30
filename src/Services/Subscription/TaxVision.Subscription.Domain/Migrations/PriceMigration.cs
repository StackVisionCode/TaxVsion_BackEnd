using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Pricing;

namespace TaxVision.Subscription.Domain.Migrations;

/// <summary>
/// PRC-01: la acción explícita de llevar a las oficinas que ya tienen un add-on o un tipo de asiento a su edición de
/// precio vigente. Hermana de <see cref="SubscriberMigration"/> (mismo molde: vista previa con token, motivo, job de una
/// oficina por transacción), pero apunta a una edición de precio y no a una edición de plan, y siempre entra en la
/// próxima renovación con aviso: nunca cambia lo ya pagado. Cancelarla deshace lo agendado que no entró.
/// </summary>
public sealed class PriceMigration : TenantlessAggregateRoot
{
    public const int MinNoticeDays = SubscriberMigration.MinNoticeDays;
    public const int MaxNoticeDays = SubscriberMigration.MaxNoticeDays;
    public const int MaxReasonLength = SubscriberMigration.MaxReasonLength;

    private readonly List<PriceMigrationOffice> _offices = [];

    private PriceMigration() { }

    public PriceConceptKind ConceptKind { get; private set; }

    /// <summary>La definición del add-on o el catálogo de asientos.</summary>
    public Guid ConceptId { get; private set; }

    /// <summary>Código del add-on o tipo de asiento.</summary>
    public string ConceptCode { get; private set; } = default!;

    public string ConceptName { get; private set; } = default!;
    public Guid ToEditionId { get; private set; }
    public int ToEditionVersion { get; private set; }
    public int NoticeDays { get; private set; }
    public string Reason { get; private set; } = default!;
    public SubscriberMigrationStatus Status { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid RequestedBy { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }
    public string? CancelReason { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public IReadOnlyCollection<PriceMigrationOffice> Offices => _offices;

    public static Result<PriceMigration> Start(
        PriceConceptKind conceptKind,
        Guid conceptId,
        string conceptCode,
        string conceptName,
        Guid toEditionId,
        int toEditionVersion,
        int noticeDays,
        string reason,
        Guid requestedBy,
        IReadOnlyCollection<PriceMigrationOfficePlan> offices,
        DateTime nowUtc
    )
    {
        if (conceptKind == PriceConceptKind.Plan)
            return Fail("PriceMigration.UsePlanMigration", "Plan prices move with a subscriber migration.");
        if (string.IsNullOrWhiteSpace(reason))
            return Fail("Catalog.ReasonRequired", "A reason is required to change the price of current offices.");
        if (reason.Trim().Length > MaxReasonLength)
            return Fail("Catalog.ReasonTooLong", $"The reason must be {MaxReasonLength} characters or fewer.");
        if (noticeDays is < MinNoticeDays or > MaxNoticeDays)
            return Fail(
                "Migration.NoticeTooShort",
                $"Offices need between {MinNoticeDays} and {MaxNoticeDays} days of notice before the change."
            );
        if (offices.Count == 0)
            return Fail("Migration.NoOffices", "No office pays another edition of this price.");

        var migration = new PriceMigration
        {
            ConceptKind = conceptKind,
            ConceptId = conceptId,
            ConceptCode = conceptCode,
            ConceptName = conceptName,
            ToEditionId = toEditionId,
            ToEditionVersion = toEditionVersion,
            NoticeDays = noticeDays,
            Reason = reason.Trim(),
            Status = SubscriberMigrationStatus.Running,
            RequestedBy = requestedBy,
            CreatedAtUtc = nowUtc,
        };
        foreach (var office in offices)
            migration._offices.Add(new PriceMigrationOffice(migration.Id, office));
        migration.CompleteIfDone(nowUtc);
        return Result.Success(migration);
    }

    public IReadOnlyList<Guid> PendingTenantIds() =>
        TenantsWith(SubscriberMigrationStatus.Running, SubscriberMigrationOutcome.Pending);

    /// <summary>Oficinas con un precio agendado que, al cancelar, hay que deshacer.</summary>
    public IReadOnlyList<Guid> ScheduledTenantIds() =>
        TenantsWith(SubscriberMigrationStatus.Cancelled, SubscriberMigrationOutcome.Scheduled);

    public bool IsPending(Guid tenantId) => FindPending(tenantId) is not null;

    public bool IsScheduled(Guid tenantId) =>
        Status == SubscriberMigrationStatus.Cancelled
        && FindOffice(tenantId)?.Outcome == SubscriberMigrationOutcome.Scheduled;

    public void MarkScheduled(Guid tenantId, DateTime effectiveAtUtc, DateTime nowUtc) =>
        Mark(tenantId, SubscriberMigrationOutcome.Scheduled, null, effectiveAtUtc, nowUtc);

    public void MarkBlocked(Guid tenantId, string reason, DateTime nowUtc) =>
        Mark(tenantId, SubscriberMigrationOutcome.Blocked, reason, null, nowUtc);

    public void MarkSkipped(Guid tenantId, string reason, DateTime nowUtc) =>
        Mark(tenantId, SubscriberMigrationOutcome.Skipped, reason, null, nowUtc);

    public void MarkUnscheduled(Guid tenantId, DateTime nowUtc)
    {
        var office = FindOffice(tenantId);
        if (office?.Outcome == SubscriberMigrationOutcome.Scheduled)
            office.Set(SubscriberMigrationOutcome.Unscheduled, "Migration cancelled", null, nowUtc);
    }

    public Result Cancel(Guid actorUserId, string reason, DateTime nowUtc)
    {
        if (Status == SubscriberMigrationStatus.Cancelled)
            return Result.Success();
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("Catalog.ReasonRequired", "A reason is required to cancel a migration."));

        Status = SubscriberMigrationStatus.Cancelled;
        CancelledAtUtc = nowUtc;
        CancelReason = reason.Trim();
        foreach (var office in _offices)
        {
            if (office.Outcome == SubscriberMigrationOutcome.Pending)
                office.Set(SubscriberMigrationOutcome.Skipped, "Migration cancelled", null, nowUtc);
        }

        return Result.Success();
    }

    private void Mark(
        Guid tenantId,
        SubscriberMigrationOutcome outcome,
        string? detail,
        DateTime? effectiveAtUtc,
        DateTime nowUtc
    )
    {
        var office = FindPending(tenantId);
        if (office is null)
            return;
        office.Set(outcome, detail, effectiveAtUtc, nowUtc);
        CompleteIfDone(nowUtc);
    }

    private PriceMigrationOffice? FindPending(Guid tenantId)
    {
        var office = FindOffice(tenantId);
        return Status == SubscriberMigrationStatus.Running && office?.Outcome == SubscriberMigrationOutcome.Pending
            ? office
            : null;
    }

    private PriceMigrationOffice? FindOffice(Guid tenantId)
    {
        foreach (var office in _offices)
        {
            if (office.TenantId == tenantId)
                return office;
        }

        return null;
    }

    private List<Guid> TenantsWith(SubscriberMigrationStatus status, SubscriberMigrationOutcome outcome)
    {
        var tenants = new List<Guid>();
        if (Status != status)
            return tenants;

        foreach (var office in _offices)
        {
            if (office.Outcome == outcome)
                tenants.Add(office.TenantId);
        }

        return tenants;
    }

    private void CompleteIfDone(DateTime nowUtc)
    {
        if (Status != SubscriberMigrationStatus.Running)
            return;

        foreach (var office in _offices)
        {
            if (office.Outcome == SubscriberMigrationOutcome.Pending)
                return;
        }

        Status = SubscriberMigrationStatus.Completed;
        CompletedAtUtc = nowUtc;
    }

    private static Result<PriceMigration> Fail(string code, string message) =>
        Result.Failure<PriceMigration>(new Error(code, message));
}

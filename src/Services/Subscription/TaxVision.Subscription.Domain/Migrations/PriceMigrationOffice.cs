using BuildingBlocks.Domain;

namespace TaxVision.Subscription.Domain.Migrations;

/// <summary>Qué le pasó a una oficina en la migración de precio. Entidad hija de <see cref="PriceMigration"/>.</summary>
public sealed class PriceMigrationOffice : BaseEntity
{
    private PriceMigrationOffice() { }

    internal PriceMigrationOffice(Guid migrationId, PriceMigrationOfficePlan plan)
    {
        PriceMigrationId = migrationId;
        TenantId = plan.TenantId;
        Outcome = plan.BlockedReason is null ? SubscriberMigrationOutcome.Pending : SubscriberMigrationOutcome.Blocked;
        Detail = plan.BlockedReason;
    }

    public Guid PriceMigrationId { get; private set; }
    public Guid TenantId { get; private set; }
    public SubscriberMigrationOutcome Outcome { get; private set; }
    public string? Detail { get; private set; }
    public DateTime? EffectiveAtUtc { get; private set; }
    public DateTime? ProcessedAtUtc { get; private set; }

    internal void Set(SubscriberMigrationOutcome outcome, string? detail, DateTime? effectiveAtUtc, DateTime nowUtc)
    {
        Outcome = outcome;
        Detail = detail;
        EffectiveAtUtc = effectiveAtUtc ?? EffectiveAtUtc;
        ProcessedAtUtc = nowUtc;
    }
}

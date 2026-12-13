using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Codes.Domain.Compensations;
using TaxVision.Codes.Domain.Definitions;
using TaxVision.Codes.Domain.Quotes;
using TaxVision.Codes.Domain.Redemptions;
using TaxVision.Codes.Domain.Reservations;
using TaxVision.Codes.Domain.Usage;
using TaxVision.Growth.Infrastructure.Persistence;
using TaxVision.Growth.Infrastructure.Persistence.Audit;
using TaxVision.Growth.Infrastructure.Persistence.Idempotency;
using TaxVision.Growth.Infrastructure.Persistence.Permissions;
using TaxVision.Referrals.Domain.Attributions;
using TaxVision.Referrals.Domain.Codes;
using TaxVision.Referrals.Domain.Fraud;
using TaxVision.Referrals.Domain.Programs;
using TaxVision.Referrals.Domain.Qualifications;
using TaxVision.Referrals.Domain.Rewards;
using TaxVision.Referrals.Domain.Shares;
using QuotaCounter = TaxVision.Growth.Infrastructure.Persistence.Referrals.ReferralRewardQuotaCounter;
using QuotaReservation = TaxVision.Growth.Infrastructure.Persistence.Referrals.ReferralRewardQuotaReservation;
using ReferredOffice = TaxVision.Growth.Infrastructure.Persistence.Referrals.ReferredOfficeProjection;
using TenantPlanCode = TaxVision.Growth.Infrastructure.Persistence.RateLimiting.TenantPlanCodeProjection;

namespace TaxVision.Growth.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra en SQL (sin cargar filas) los códigos, referidos y proyecciones de la oficina purgada; la auditoría
/// se conserva (decisión del dueño).
/// Los códigos y programas de plataforma llevan el tenant de plataforma y no se tocan. Antes de tener oficina, el alta
/// del referido guarda sus filas con su id de onboarding: también se borran. En un referido entre oficinas, lo que la
/// otra oficina todavía referencia (FK) se queda para no romper su registro.
/// </summary>
public sealed class GrowthTenantPurge(GrowthDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Growth";

    /// <summary>Lo que se borra, hijas antes que sus padres.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(CodeCompensation),
        typeof(CodeRedemption),
        typeof(LateCommitReview),
        typeof(CodeReservation),
        typeof(CodeQuote),
        typeof(CodeUsageCounter),
        typeof(CodeScope),
        typeof(CodeRuleVersion),
        typeof(CodeDefinition),
        typeof(ReferralRewardAttempt),
        typeof(ReferrerBenefit),
        typeof(ReferralFraudReview),
        typeof(ReferralRewardCase),
        typeof(ReferralQualification),
        typeof(ReferralCodeShare),
        typeof(ReferralAttribution),
        typeof(ReferralCode),
        typeof(ReferralProgram),
        typeof(OnboardingReferralRejection),
        typeof(ReferredOffice),
        typeof(QuotaReservation),
        typeof(QuotaCounter),
        typeof(ProcessedBusinessMessage),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCode),
    ];

    /// <summary>Lo que no se borra y por qué.</summary>
    public static IReadOnlyDictionary<Type, string> KeptEntities { get; } =
        new Dictionary<Type, string>
        {
            [typeof(AdminIdempotencyKey)] = "Platform operator idempotency keys, no tenant; they expire.",
            [typeof(CodeDiscountCapSettings)] = "Platform discount cap for codes, a single row with no tenant.",
            [typeof(ReferralReversalSettings)] = "Platform referral reversal rules, a single row with no tenant.",
            // Auditoría de la oficina, decisión del dueño.
            [typeof(GrowthAuditEntry)] = TenantPurgeLegalExceptions.OfficeAuditRecords,
        };

    public string Service => ServiceName;

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty || tenantId == PlatformTenant.Id)
            return new TenantPurgeOutcome(0);

        var keys = await OwnedKeysAsync(tenantId, ct);
        long deleted = 0;

        // Codes: una fila que otra oficina todavía referencia se queda.
        deleted += await Owned<CodeCompensation>(keys).ExecuteDeleteAsync(ct);
        deleted += await Owned<CodeRedemption>(keys)
            .Where(r => !Set<CodeCompensation>().Any(c => c.RedemptionId == r.Id))
            .ExecuteDeleteAsync(ct);
        deleted += await Owned<LateCommitReview>(keys).ExecuteDeleteAsync(ct);
        deleted += await Owned<CodeReservation>(keys)
            .Where(r => !Set<CodeRedemption>().Any(x => x.ReservationId == r.Id))
            .ExecuteDeleteAsync(ct);
        deleted += await Owned<CodeQuote>(keys)
            .Where(q => !Set<CodeReservation>().Any(r => r.QuoteId == q.Id))
            .ExecuteDeleteAsync(ct);
        deleted += await Owned<CodeUsageCounter>(keys).ExecuteDeleteAsync(ct);
        deleted += await Owned<CodeScope>(keys)
            .Where(s => FreeDefinitions(keys).Any(d => d.Id == s.CodeDefinitionId))
            .ExecuteDeleteAsync(ct);
        deleted += await Owned<CodeRuleVersion>(keys)
            .Where(v => FreeDefinitions(keys).Any(d => d.Id == v.CodeDefinitionId))
            .Where(v => !Set<CodeQuote>().Any(q => q.CodeRuleVersionId == v.Id))
            .ExecuteDeleteAsync(ct);
        deleted += await FreeDefinitions(keys)
            .Where(d => !Set<CodeRuleVersion>().Any(v => v.CodeDefinitionId == d.Id))
            .ExecuteDeleteAsync(ct);

        // Referrals: igual; así el registro de la otra oficina en un referido cruzado queda entero.
        deleted += await Owned<ReferralRewardAttempt>(keys).ExecuteDeleteAsync(ct);
        deleted += await Owned<ReferrerBenefit>(keys).ExecuteDeleteAsync(ct);
        deleted += await Owned<ReferralFraudReview>(keys).ExecuteDeleteAsync(ct);
        deleted += await Owned<ReferralRewardCase>(keys)
            .Where(c => !Set<ReferralFraudReview>().Any(f => f.RewardCaseId == c.Id))
            .Where(c => !Set<ReferralRewardAttempt>().Any(a => a.RewardCaseId == c.Id))
            .Where(c => !Set<ReferrerBenefit>().Any(b => b.RewardCaseId == c.Id))
            .ExecuteDeleteAsync(ct);
        deleted += await Owned<ReferralQualification>(keys)
            .Where(q => !Set<ReferralRewardCase>().Any(c => c.QualificationId == q.Id))
            .ExecuteDeleteAsync(ct);
        deleted += await Owned<ReferralCodeShare>(keys).ExecuteDeleteAsync(ct);
        deleted += await Owned<ReferralAttribution>(keys)
            .Where(a => !Set<ReferralRewardCase>().Any(c => c.AttributionId == a.Id))
            .Where(a => !Set<ReferralQualification>().Any(q => q.AttributionId == a.Id))
            .Where(a => !Set<ReferralFraudReview>().Any(f => f.AttributionId == a.Id))
            .Where(a => !Set<ReferrerBenefit>().Any(b => b.AttributionId == a.Id))
            .ExecuteDeleteAsync(ct);
        deleted += await Owned<ReferralCode>(keys)
            .Where(c => !Set<ReferralAttribution>().Any(a => a.ReferralCodeId == c.Id))
            .Where(c => !Set<ReferralCodeShare>().Any(s => s.ReferralCodeId == c.Id))
            .ExecuteDeleteAsync(ct);
        deleted += await Owned<ReferralProgram>(keys)
            .Where(p => !Set<ReferralCode>().Any(c => c.ProgramId == p.Id))
            .Where(p => !Set<ReferralAttribution>().Any(a => a.ProgramId == p.Id))
            .Where(p => !Set<ReferralQualification>().Any(q => q.ProgramId == p.Id))
            .Where(p => !Set<ReferralRewardCase>().Any(c => c.ProgramId == p.Id))
            .Where(p => !Set<ReferralFraudReview>().Any(f => f.ProgramId == p.Id))
            .ExecuteDeleteAsync(ct);
        deleted += await Owned<OnboardingReferralRejection>(keys).ExecuteDeleteAsync(ct);
        deleted += await Owned<ReferredOffice>(keys).ExecuteDeleteAsync(ct);
        deleted += await Owned<QuotaReservation>(keys).ExecuteDeleteAsync(ct);
        deleted += await Owned<QuotaCounter>(keys).ExecuteDeleteAsync(ct);

        deleted += await Owned<ProcessedBusinessMessage>(keys).ExecuteDeleteAsync(ct);
        deleted += await Owned<UserPermissionsProjection>(keys).ExecuteDeleteAsync(ct);
        deleted += await Owned<RolePermissionsProjection>(keys).ExecuteDeleteAsync(ct);
        deleted += await Owned<TenantPlanCode>(keys).ExecuteDeleteAsync(ct);
        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: TenantPurgeLegalExceptions.CodesFor(ServiceName)
        );
    }

    // La oficina y los ids de onboarding con que se dio de alta (atribución T2T y su proyección).
    private async Task<List<Guid>> OwnedKeysAsync(Guid tenantId, CancellationToken ct)
    {
        var fromAttributions = await Set<ReferralAttribution>()
            .Where(a => a.RefereeTenantId == tenantId && EF.Property<Guid>(a, "TenantId") == a.RefereeId)
            .Select(a => a.RefereeId)
            .ToListAsync(ct);
        var fromOffices = await Scope<ReferredOffice>(tenantId)
            .Where(o => o.OnboardingId != null)
            .Select(o => o.OnboardingId!.Value)
            .ToListAsync(ct);
        return fromAttributions
            .Concat(fromOffices)
            .Append(tenantId)
            .Where(id => id != Guid.Empty && id != PlatformTenant.Id)
            .Distinct()
            .ToList();
    }

    // Definiciones de la oficina que ninguna fila restante usa.
    private IQueryable<CodeDefinition> FreeDefinitions(List<Guid> keys) =>
        Owned<CodeDefinition>(keys)
            .Where(d => !Set<CodeQuote>().Any(q => q.CodeDefinitionId == d.Id))
            .Where(d => !Set<CodeReservation>().Any(r => r.CodeDefinitionId == d.Id))
            .Where(d => !Set<CodeRedemption>().Any(r => r.CodeDefinitionId == d.Id))
            .Where(d => !Set<CodeUsageCounter>().Any(u => u.CodeDefinitionId == d.Id));

    // Sin filtros de consulta: el contexto lleva el tenant purgado y ocultaría las referencias de otras oficinas.
    private IQueryable<T> Set<T>()
        where T : class => db.Set<T>().IgnoreQueryFilters();

    private IQueryable<T> Scope<T>(Guid tenantId)
        where T : class => Set<T>().Where(e => EF.Property<Guid>(e, "TenantId") == tenantId);

    private IQueryable<T> Owned<T>(List<Guid> keys)
        where T : class => Set<T>().Where(e => keys.Contains(EF.Property<Guid>(e, "TenantId")));
}

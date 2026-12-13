using System.Linq.Expressions;
using System.Reflection;
using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Domain;
using BuildingBlocks.EfCore;
using BuildingBlocks.Persistence;
using BuildingBlocks.Quotas;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Domain.Permissions;
using TaxVision.Campaigns.Domain.RateLimiting;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Scheduling;
using TaxVision.Campaigns.Domain.Senders;
using TaxVision.Campaigns.Domain.Templates;

namespace TaxVision.Campaigns.Infrastructure.Persistence;

/// <summary>
/// DbContext del servicio Campaigns. Slice 1: solo el aggregate <see cref="Campaign"/>. Filtro
/// global fail-closed por <c>TenantId</c> (safety net EF Core, defense-in-depth) — mismo patrón que
/// <c>NotesDbContext</c>.
/// </summary>
public sealed class CampaignsDbContext(DbContextOptions<CampaignsDbContext> options, ITenantContext tenantContext)
    : DbContext(options),
        IUnitOfWork
{
    public DbSet<Campaign> Campaigns => Set<Campaign>();
    public DbSet<CampaignRun> CampaignRuns => Set<CampaignRun>();
    public DbSet<CampaignRecipient> CampaignRecipients => Set<CampaignRecipient>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<ContactList> ContactLists => Set<ContactList>();
    public DbSet<SenderProfile> SenderProfiles => Set<SenderProfile>();
    public DbSet<TaxVision.Campaigns.Domain.Unsubscribes.EmailUnsubscribe> EmailUnsubscribes =>
        Set<TaxVision.Campaigns.Domain.Unsubscribes.EmailUnsubscribe>();
    public DbSet<TaxVision.Campaigns.Domain.Offices.OfficeFooterRef> OfficeFooterRefs =>
        Set<TaxVision.Campaigns.Domain.Offices.OfficeFooterRef>();

    // P32: ventana de SMS de cada oficina.
    public DbSet<TaxVision.Campaigns.Domain.Settings.CampaignSmsWindow> CampaignSmsWindows =>
        Set<TaxVision.Campaigns.Domain.Settings.CampaignSmsWindow>();
    public DbSet<CampaignTemplate> CampaignTemplates => Set<CampaignTemplate>();
    public DbSet<CampaignSchedule> CampaignSchedules => Set<CampaignSchedule>();
    public DbSet<CampaignScheduleHandover> CampaignScheduleHandovers => Set<CampaignScheduleHandover>();
    public DbSet<UserPermissionsProjection> UserPermissionsProjections => Set<UserPermissionsProjection>();
    public DbSet<RolePermissionsProjection> RolePermissionsProjections => Set<RolePermissionsProjection>();
    public DbSet<TenantPlanCodeProjection> TenantPlanCodeProjections => Set<TenantPlanCodeProjection>();

    // CMP-019: restricción del canal Push o In-App de cada oficina y su historial.
    public DbSet<CampaignChannelControl> CampaignChannelControls => Set<CampaignChannelControl>();
    public DbSet<CampaignChannelControlHistoryEntry> CampaignChannelControlHistory =>
        Set<CampaignChannelControlHistoryEntry>();

    // Política de plataforma de Push e In-App (una fila, sin oficina) y su historial.
    public DbSet<TaxVision.Campaigns.Domain.FreeChannels.FreeChannelPolicy> FreeChannelPolicies =>
        Set<TaxVision.Campaigns.Domain.FreeChannels.FreeChannelPolicy>();
    public DbSet<TaxVision.Campaigns.Domain.FreeChannels.FreeChannelPolicyChange> FreeChannelPolicyChanges =>
        Set<TaxVision.Campaigns.Domain.FreeChannels.FreeChannelPolicyChange>();

    // F1-04 (CA-04): pruebas de consentimiento de marketing y la política de plataforma con su historial.
    public DbSet<TaxVision.Campaigns.Domain.Consent.MarketingConsent> MarketingConsents =>
        Set<TaxVision.Campaigns.Domain.Consent.MarketingConsent>();
    public DbSet<TaxVision.Campaigns.Domain.Consent.MarketingConsentPolicy> MarketingConsentPolicies =>
        Set<TaxVision.Campaigns.Domain.Consent.MarketingConsentPolicy>();
    public DbSet<TaxVision.Campaigns.Domain.Consent.MarketingConsentPolicyChange> MarketingConsentPolicyChanges =>
        Set<TaxVision.Campaigns.Domain.Consent.MarketingConsentPolicyChange>();

    // P2 — proyección compartida de asignaciones cliente↔staff (kit BuildingBlocks.CustomerVisibility),
    // mantenida por el snapshot CustomerAssignmentsChanged de Customer. Acota la audiencia "Clients".
    public DbSet<CustomerAssignmentProjection> CustomerAssignmentProjections => Set<CustomerAssignmentProjection>();

    // Claves Idempotency-Key de las escrituras de plataforma (24 h).
    public DbSet<Idempotency.AdminIdempotencyKey> AdminIdempotencyKeys => Set<Idempotency.AdminIdempotencyKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());
        modelBuilder.ApplyCustomerAssignmentProjection();
        modelBuilder.ApplyTenantTimeZoneProjection();
        // PB2: libro de cuota común (QuotaCounters y QuotaReservations).
        modelBuilder.ApplyQuotaLedger();
        ApplyFailClosedTenantFilter(modelBuilder);
        base.OnModelCreating(modelBuilder);
        // Al final: también cubre las proyecciones y tipos agregados arriba.
        modelBuilder.UseUtcDateTimes();
    }

    private Guid EffectiveTenantId => tenantContext.HasTenant ? tenantContext.TenantId : Guid.Empty;

    private void ApplyFailClosedTenantFilter(ModelBuilder modelBuilder)
    {
        var contextConstant = Expression.Constant(this);
        var effectiveTenantIdAccess = Expression.Property(contextConstant, nameof(EffectiveTenantId));

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (!typeof(ITenantOwned).IsAssignableFrom(entityType.ClrType))
                continue;

            var parameter = Expression.Parameter(entityType.ClrType, "e");
            var tenantProperty = Expression.Property(parameter, nameof(ITenantOwned.TenantId));

            var filter = Expression.Lambda(Expression.Equal(tenantProperty, effectiveTenantIdAccess), parameter);
            modelBuilder.Entity(entityType.ClrType).HasQueryFilter(filter);
        }
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConflictException(
                "Persistence.ConcurrencyConflict",
                "The record changed while the operation was in progress.",
                ex
            );
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new ConflictException(
                "Persistence.UniqueConstraint",
                "A record with the same unique values already exists.",
                ex
            );
        }
    }
}

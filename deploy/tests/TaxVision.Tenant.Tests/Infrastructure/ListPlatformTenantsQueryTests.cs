using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Tenant.Application.Tenants.Platform;
using TaxVision.Tenant.Domain.Enums;
using TaxVision.Tenant.Domain.RateLimiting;
using TaxVision.Tenant.Infrastructure.Persistence;
using TenantEntity = TaxVision.Tenant.Domain.Tenant;

namespace TaxVision.Tenant.Tests.Infrastructure;

/// <summary>V2-F5-L03: directorio de oficinas con filtros, total y estado comercial de la proyección local.</summary>
public sealed class ListPlatformTenantsQueryTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Filters_by_status_plan_and_hold()
    {
        await using var db = NewDb();
        var heldPro = Seed(db, "Held Pro", "held-pro", plan: "pro", status: "Active", heldAtUtc: Now);
        heldPro.ChangeStatus(EnumTenantStatus.TenantStatus.Suspended);
        Seed(db, "Free Pro", "free-pro", plan: "pro", status: "Active", heldAtUtc: null);
        var heldBasic = Seed(db, "Held Basic", "held-basic", plan: "basic", status: "PastDue", heldAtUtc: Now);
        heldBasic.ChangeStatus(EnumTenantStatus.TenantStatus.Suspended);
        await db.SaveChangesAsync();

        var page = await ListAsync(
            db,
            new PlatformTenantFilter(
                Status: EnumTenantStatus.TenantStatus.Suspended,
                PlanCode: "pro",
                BillingHeld: true
            )
        );

        var only = Assert.Single(page.Items);
        Assert.Equal(heldPro.Id, only.Id);
        Assert.Equal("Suspended", only.Status);
        Assert.Equal("Active", only.CommercialStatus);
        Assert.True(only.BillingHeld);
        Assert.Equal(Now, only.BillingHeldAtUtc);

        var pastDue = await ListAsync(db, new PlatformTenantFilter(CommercialStatus: "PastDue"));
        Assert.Equal(heldBasic.Id, Assert.Single(pastDue.Items).Id);

        var searched = await ListAsync(db, new PlatformTenantFilter(Search: "free-"));
        Assert.Equal("Free Pro", Assert.Single(searched.Items).Name);
    }

    [Fact]
    public async Task Filters_by_ids_so_the_console_can_name_the_offices_of_a_page()
    {
        await using var db = NewDb();
        var first = Seed(db, "Rivera Tax", "rivera", plan: "pro", status: "Active", heldAtUtc: null);
        Seed(db, "Other Office", "other", plan: "pro", status: "Active", heldAtUtc: null);
        var third = Seed(db, "Lopez CPA", "lopez", plan: "pro", status: "Active", heldAtUtc: null);
        await db.SaveChangesAsync();

        var page = await ListAsync(db, new PlatformTenantFilter(Ids: [first.Id, third.Id, Guid.NewGuid()]));

        Assert.Equal(["Lopez CPA", "Rivera Tax"], page.Items.Select(i => i.Name).Order());
        Assert.Equal(2, page.Total);
    }

    [Fact]
    public async Task Returns_total()
    {
        await using var db = NewDb();
        for (var i = 0; i < 5; i++)
            Seed(db, $"Office {i}", $"office-{i}", plan: "pro", status: "Active", heldAtUtc: null);
        await db.SaveChangesAsync();

        var page = await ListAsync(db, new PlatformTenantFilter(Sort: "-name"), page: 2, pageSize: 2);

        Assert.Equal(5, page.Total);
        Assert.Equal(2, page.Page);
        Assert.Equal(["Office 2", "Office 1"], page.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task Excludes_platform_tenant()
    {
        await using var db = NewDb();
        Seed(db, "Acme Tax", "acme-tax", plan: "pro", status: "Active", heldAtUtc: null);
        await db.SaveChangesAsync();

        var page = await ListAsync(db, new PlatformTenantFilter());

        Assert.Equal(1, page.Total);
        Assert.DoesNotContain(page.Items, i => i.Id == PlatformTenant.Id);
    }

    [Fact]
    public async Task Office_without_projection_still_lists()
    {
        await using var db = NewDb();
        db.Tenants.Add(TenantEntity.Create("New Office", "new-office", "Etc/UTC", Now).Value);
        await db.SaveChangesAsync();

        var item = Assert.Single((await ListAsync(db, new PlatformTenantFilter())).Items);

        Assert.Null(item.PlanCode);
        Assert.Null(item.CommercialStatus);
        Assert.False(item.BillingHeld);
    }

    [Theory]
    [InlineData(0, 25)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    public async Task Rejects_page_outside_the_cap(int page, int pageSize)
    {
        await using var db = NewDb();

        var result = await ListPlatformTenantsHandler.Handle(
            new ListPlatformTenantsQuery(new PlatformTenantFilter(), page, pageSize),
            new PlatformTenantReader(db),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Tenant.Pagination", result.Error.Code);
    }

    [Fact]
    public async Task Rejects_unknown_sort()
    {
        await using var db = NewDb();

        var result = await ListPlatformTenantsHandler.Handle(
            new ListPlatformTenantsQuery(new PlatformTenantFilter(Sort: "revenue"), 1, 25),
            new PlatformTenantReader(db),
            CancellationToken.None
        );

        Assert.Equal("Tenant.Sort", result.Error.Code);
    }

    private static async Task<PlatformTenantPage> ListAsync(
        TenantDbContext db,
        PlatformTenantFilter filter,
        int page = 1,
        int pageSize = 25
    )
    {
        var result = await ListPlatformTenantsHandler.Handle(
            new ListPlatformTenantsQuery(filter, page, pageSize),
            new PlatformTenantReader(db),
            CancellationToken.None
        );
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    internal static TenantEntity Seed(
        TenantDbContext db,
        string name,
        string subdomain,
        string plan,
        string status,
        DateTime? heldAtUtc
    )
    {
        var tenant = TenantEntity.Create(name, subdomain, "Etc/UTC", Now).Value;
        db.Tenants.Add(tenant);
        var projection = TenantPlanCodeProjection.Create(tenant.Id, plan, 1);
        projection.ApplyCommercial(1, status, heldAtUtc is not null, heldAtUtc);
        db.TenantPlanCodeProjections.Add(projection);
        return tenant;
    }

    internal static TenantDbContext NewDb()
    {
        var db = new TenantDbContext(
            new DbContextOptionsBuilder<TenantDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new NoTenantContext()
        );
        // Siembra la oficina de plataforma (HasData).
        db.Database.EnsureCreated();
        return db;
    }

    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }
}

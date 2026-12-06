using BuildingBlocks.Tenancy;
using TaxVision.Tenant.Application.Tenants.Platform;
using TaxVision.Tenant.Domain.Enums;
using TaxVision.Tenant.Domain.Profiles;
using TaxVision.Tenant.Infrastructure.Persistence;
using TaxVision.Tenant.Tests.TestSupport;

namespace TaxVision.Tenant.Tests.Infrastructure;

/// <summary>V2-F5-L04: ficha de la oficina para la consola y su perfil con el EIN enmascarado.</summary>
public sealed class GetPlatformTenantQueryTests
{
    [Fact]
    public async Task Masks_office_ein()
    {
        await using var db = ListPlatformTenantsQueryTests.NewDb();
        var tenant = ListPlatformTenantsQueryTests.Seed(db, "Acme Tax", "acme-tax", "pro", "Active", null);
        await db.SaveChangesAsync();
        var profiles = new InMemoryOfficeProfileRepository();
        var profile = OfficeProfile.CreateEmpty(tenant.Id);
        Assert.True(profile.Update(OfficeProfileDrafts.Full(), Guid.NewGuid(), DateTime.UtcNow).IsSuccess);
        profiles.Profiles.Add(profile);

        var result = await GetPlatformTenantProfileHandler.Handle(
            new GetPlatformTenantProfileQuery(tenant.Id),
            new PlatformTenantReader(db),
            profiles,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("**-***6789", result.Value.Ein);
        Assert.Equal("Acme Tax Services LLC", result.Value.LegalName);
    }

    [Fact]
    public async Task Returns_header_with_plan_and_billing_hold()
    {
        await using var db = ListPlatformTenantsQueryTests.NewDb();
        var heldAt = new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc);
        var tenant = ListPlatformTenantsQueryTests.Seed(db, "Acme Tax", "acme-tax", "pro", "Active", heldAt);
        tenant.ChangeStatus(
            EnumTenantStatus.TenantStatus.Suspended,
            "Suspended while the bank reviews a dispute.",
            null,
            Guid.NewGuid(),
            tenant.Version,
            DateTime.UtcNow,
            "dispute"
        );
        await db.SaveChangesAsync();

        var result = await GetPlatformTenantHandler.Handle(
            new GetPlatformTenantQuery(tenant.Id),
            new PlatformTenantReader(db),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var detail = result.Value;
        Assert.Equal("acme-tax", detail.Subdomain);
        Assert.Equal("Suspended", detail.Status);
        Assert.Equal("pro", detail.PlanCode);
        Assert.Equal("Active", detail.CommercialStatus);
        Assert.True(detail.BillingHeld);
        Assert.Equal(heldAt, detail.BillingHeldAtUtc);
        Assert.Equal("Etc/UTC", detail.DefaultTimeZoneId);
        Assert.Equal(tenant.Version, detail.Version);
        Assert.Equal("dispute", detail.LastStatusChange!.ReasonCode);
    }

    [Fact]
    public async Task Platform_tenant_is_not_found()
    {
        await using var db = ListPlatformTenantsQueryTests.NewDb();
        var reader = new PlatformTenantReader(db);

        var detail = await GetPlatformTenantHandler.Handle(
            new GetPlatformTenantQuery(PlatformTenant.Id),
            reader,
            CancellationToken.None
        );
        var profile = await GetPlatformTenantProfileHandler.Handle(
            new GetPlatformTenantProfileQuery(PlatformTenant.Id),
            reader,
            new InMemoryOfficeProfileRepository(),
            CancellationToken.None
        );

        Assert.Equal("Tenant.NotFound", detail.Error.Code);
        Assert.Equal("Tenant.NotFound", profile.Error.Code);
    }
}

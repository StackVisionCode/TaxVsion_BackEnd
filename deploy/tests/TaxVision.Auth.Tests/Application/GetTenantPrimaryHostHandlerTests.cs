using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.TenantDomains.Internal.Queries;
using TaxVision.Auth.Domain.TenantDomains;
using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Tests.Application;

/// <summary>El dato interno de la oficina lleva su host, su zona horaria y su nombre de registro.</summary>
public sealed class GetTenantPrimaryHostHandlerTests
{
    [Fact]
    public async Task Carries_the_registered_name_so_other_services_can_identify_the_office()
    {
        var tenantId = Guid.NewGuid();
        var domain = TenantDomain
            .CreateSubdomain(
                tenantId,
                SubdomainSlug.Create("lopez").Value,
                "taxoffix.io",
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        domain.MarkActive(DateTime.UtcNow);
        var domains = new FakeTenantDomainRepository();
        domains.Seed(domain);
        var tenants = new InMemoryTenantRegistry();
        tenants.Add(Tenant.Register(tenantId, "Lopez Tax LLC", "lopez", TenantKind.Customer, "America/New_York").Value);

        var result = await GetTenantPrimaryHostHandler.Handle(
            new GetTenantPrimaryHostQuery(tenantId),
            domains,
            FixedPlatformSettings.For("taxoffix.io"),
            tenants,
            CancellationToken.None
        );

        Assert.Equal(
            new TenantPrimaryHostResponse("lopez.taxoffix.io", "America/New_York", "Lopez Tax LLC"),
            result.Value
        );
    }
}

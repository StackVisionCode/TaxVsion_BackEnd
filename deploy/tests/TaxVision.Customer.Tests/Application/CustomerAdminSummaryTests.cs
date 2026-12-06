using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Application.Platform;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Customers.ValueObjects;
using TaxVision.Customer.Infrastructure.Persistence;
using DomainCustomer = TaxVision.Customer.Domain.Customers.Customer;

namespace TaxVision.Customer.Tests.Application;

/// <summary>Ficha de la oficina para la consola: solo conteos de clientes por estado y tipo, de esa oficina.</summary>
public sealed class CustomerAdminSummaryTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public async Task Returns_counts_only()
    {
        PersonalDataFreeContract.AssertHasNoPersonalFields(typeof(CustomerTenantSummaryResponse));
        Assert.All(
            typeof(CustomerTenantSummaryResponse).GetProperties(),
            property => Assert.Equal(typeof(int), property.PropertyType)
        );

        var databaseName = Guid.NewGuid().ToString();
        var tenantId = Guid.NewGuid();
        await using (var seed = CreateContext(databaseName))
        {
            seed.Customers.Add(NewCustomer(tenantId, _ => Result.Success()));
            seed.Customers.Add(NewCustomer(tenantId, _ => Result.Success()));
            seed.Customers.Add(NewCustomer(tenantId, c => c.Deactivate(Admin)));
            seed.Customers.Add(NewCustomer(tenantId, c => c.Archive(Admin)));
            // Otra oficina: no cuenta.
            seed.Customers.Add(NewCustomer(Guid.NewGuid(), _ => Result.Success()));
            await seed.SaveChangesAsync();
        }

        // El operador no tiene la oficina en su token: el filtro ambiental queda vacío y la lectura usa la ruta.
        await using var db = CreateContext(databaseName);
        var summary = await GetCustomerTenantSummaryHandler.Handle(
            new GetCustomerTenantSummaryQuery(tenantId),
            new CustomerPlatformReadService(db),
            CancellationToken.None
        );

        Assert.Equal(new CustomerTenantSummaryResponse(4, 2, 1, 1, 4, 0), summary);
    }

    [Fact]
    public async Task Empty_office_returns_zeros()
    {
        await using var db = CreateContext(Guid.NewGuid().ToString());

        var summary = await new CustomerPlatformReadService(db).GetTenantSummaryAsync(Guid.NewGuid(), default);

        Assert.Equal(new CustomerTenantSummaryResponse(0, 0, 0, 0, 0, 0), summary);
    }

    internal static CustomerDbContext CreateContext(string databaseName) =>
        new(
            new DbContextOptionsBuilder<CustomerDbContext>().UseInMemoryDatabase(databaseName).Options,
            new OperatorTenant()
        );

    private static DomainCustomer NewCustomer(Guid tenantId, Func<DomainCustomer, Result> arrange)
    {
        var customer = DomainCustomer
            .Register(
                tenantId,
                CustomerKind.Individual,
                PersonalName.Create("Ada", "Client").Value,
                null,
                EmailAddress.Create($"summary-{Guid.NewGuid():N}@example.test").Value,
                null,
                Language.En,
                Admin
            )
            .Value;
        Assert.True(arrange(customer).IsSuccess);
        return customer;
    }

    // Tenant del operador (Platform), nunca el de la oficina consultada.
    private sealed class OperatorTenant : ITenantContext
    {
        public Guid TenantId => PlatformTenant.Id;
        public bool HasTenant => true;

        public void SetTenant(Guid tenantId) { }
    }
}

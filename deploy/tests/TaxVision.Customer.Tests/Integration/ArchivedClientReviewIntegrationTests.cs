using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Application.Privacy;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Customers.ValueObjects;
using TaxVision.Customer.Domain.Privacy;
using TaxVision.Customer.Infrastructure.Erasure;
using DomainCustomer = TaxVision.Customer.Domain.Customers.Customer;

namespace TaxVision.Customer.Tests.Integration;

/// <summary>
/// PB-14 (D-95) contra SQL real: la revisión mensual lista los clientes archivados sin actividad desde el corte, avisa una
/// sola vez al mes y no borra nada.
/// </summary>
public sealed class ArchivedClientReviewIntegrationTests(CustomerTemporaryDatabase database)
    : IClassFixture<CustomerTemporaryDatabase>
{
    private static readonly Guid Admin = Guid.NewGuid();
    private readonly Guid _tenant = Guid.NewGuid();

    [Fact(Timeout = 120_000)]
    public async Task Only_archived_clients_inactive_since_the_cutoff_are_listed()
    {
        var now = DateTime.UtcNow;
        var stale = await SeedAsync("Old", archived: true, lastActivity: now.AddYears(-8));
        await SeedAsync("Recent", archived: true, lastActivity: now.AddYears(-2));
        await SeedAsync("Active", archived: false, lastActivity: now.AddYears(-9));
        var cutoff = ArchivedClientReview.CutoffFor(now, 7);

        await using var db = database.NewContext(_tenant);
        var store = new ArchivedClientReviewStore(db);

        Assert.Equal(1, await store.CountStaleArchivedAsync(_tenant, cutoff, CancellationToken.None));
        var item = Assert.Single(await store.ListStaleArchivedAsync(_tenant, cutoff, 50, CancellationToken.None));
        Assert.Equal(stale, item.Id);
        Assert.True(item.LastActivityAtUtc < cutoff);
        Assert.Contains(_tenant, await store.ListTenantsWithStaleArchivedAsync(cutoff, CancellationToken.None));
    }

    [Fact(Timeout = 120_000)]
    public async Task The_review_notifies_once_a_month_and_keeps_every_client()
    {
        var now = DateTime.UtcNow;
        await SeedAsync("Old one", archived: true, lastActivity: now.AddYears(-8));
        await SeedAsync("Old two", archived: true, lastActivity: now.AddYears(-10));
        var published = new List<object>();

        Assert.True(await RecordAsync(now, published));
        Assert.False(await RecordAsync(now, published));

        var evt = Assert.IsType<ArchivedClientsReviewDueIntegrationEvent>(Assert.Single(published));
        Assert.Equal(_tenant, evt.TenantId);
        Assert.Equal(2, evt.StaleCount);
        Assert.Equal(7, evt.InactiveYears);
        Assert.Equal(ArchivedClientReview.PeriodOf(now), evt.Period);

        await using var db = database.NewContext(_tenant);
        Assert.Equal(2, await db.Customers.IgnoreQueryFilters().CountAsync(c => c.TenantId == _tenant));
        Assert.Equal(
            1,
            await db.Set<ArchivedClientReview>().IgnoreQueryFilters().CountAsync(r => r.TenantId == _tenant)
        );
    }

    private async Task<bool> RecordAsync(DateTime now, List<object> published)
    {
        await using var db = database.NewContext(_tenant);
        var recorded = await ArchivedClientReviewSweep.RecordForTenantAsync(
            _tenant,
            7,
            now,
            new ArchivedClientReviewStore(db),
            message =>
            {
                published.Add(message);
                return ValueTask.CompletedTask;
            },
            CancellationToken.None
        );
        await db.SaveChangesAsync();
        return recorded;
    }

    private async Task<Guid> SeedAsync(string lastName, bool archived, DateTime lastActivity)
    {
        var customer = DomainCustomer
            .Register(
                _tenant,
                CustomerKind.Individual,
                PersonalName.Create("Ana", lastName).Value,
                null,
                EmailAddress.Create($"ana-{Guid.NewGuid():N}@example.test").Value,
                null,
                Language.En,
                Admin
            )
            .Value;
        if (archived)
            Assert.True(customer.Archive(Admin).IsSuccess);

        await using var db = database.NewContext(_tenant);
        db.Customers.Add(customer);
        await db.SaveChangesAsync();

        // Fechas viejas solo en la fila propia de la prueba.
        await db
            .Customers.IgnoreQueryFilters()
            .Where(c => c.Id == customer.Id)
            .ExecuteUpdateAsync(set =>
                set.SetProperty(c => c.CreatedAtUtc, lastActivity.AddDays(-30))
                    .SetProperty(c => c.UpdatedAtUtc, lastActivity)
                    .SetProperty(c => c.ArchivedAtUtc, archived ? lastActivity : null)
            );
        return customer.Id;
    }
}

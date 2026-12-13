using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Billing.Application.Purge;
using TaxVision.Billing.Domain.Invoices;
using TaxVision.Billing.Domain.ValueObjects;
using TaxVision.Billing.Infrastructure.Persistence;
using TaxVision.Billing.Infrastructure.Persistence.Purge;
using Xunit;

namespace TaxVision.Billing.Tests.Integration;

/// <summary>PB-07 contra SQL real (base temporal): después de "Delete client" el nombre ya no queda en Billing.</summary>
[Collection(BillingTestDatabase.Collection)]
public sealed class BillingCustomerErasureConsumerTests(BillingTestDatabase database) : IAsyncLifetime
{
    private static readonly Guid Actor = Guid.NewGuid();
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _customerId = Guid.NewGuid();
    private readonly Guid _otherCustomerId = Guid.NewGuid();
    private readonly Guid _erasureId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await using var db = NewContext();
        var paid = Issued(_customerId, "INV-2026-90001");
        Assert.True(
            paid.ApplyPayment(
                InvoicePaymentSource.Manual,
                Guid.NewGuid().ToString(),
                Money.Create(12_500, "USD").Value,
                PaymentMethod.Cash,
                DateTime.UtcNow,
                Actor
            ).IsSuccess
        );
        var voided = Issued(_customerId, "INV-2026-90003");
        Assert.True(voided.Void("Jane Doe moved away", DateTime.UtcNow, Actor).IsSuccess);
        db.Invoices.AddRange(paid, Draft(_customerId), voided, Issued(_otherCustomerId, "INV-2026-90002"));
        db.CustomerAssignmentProjections.Add(
            CustomerAssignmentProjection.Create(_tenantId, _customerId, Guid.NewGuid(), DateTime.UtcNow)
        );
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        var invoices = db.Invoices.IgnoreQueryFilters().Where(i => i.TenantId == _tenantId);
        await db.Set<InvoicePayment>()
            .IgnoreQueryFilters()
            .Where(p => invoices.Any(i => i.Id == p.InvoiceId))
            .ExecuteDeleteAsync();
        await db.Set<InvoiceStatusChange>()
            .IgnoreQueryFilters()
            .Where(s => invoices.Any(i => i.Id == s.InvoiceId))
            .ExecuteDeleteAsync();
        await invoices.ExecuteDeleteAsync();
        await db
            .CustomerAssignmentProjections.IgnoreQueryFilters()
            .Where(a => a.TenantId == _tenantId)
            .ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Customer_name_and_contact_are_gone_but_amounts_stay()
    {
        await using (var db = NewContext())
        {
            var ack = await HandleAsync(db, attempt: 1);

            Assert.NotNull(ack);
            Assert.Equal("Billing", ack.Service);
            Assert.Equal(_erasureId, ack.ErasureId);
            Assert.Equal(_customerId, ack.CustomerId);
            Assert.Equal(3, ack.AnonymizedRecords);
            Assert.Equal(1, ack.DeletedRecords);
            Assert.Contains(BillingCustomerErasureParticipant.InvoiceAmounts, ack.Retained);
        }

        await using var check = NewContext();
        var erased = await check
            .Invoices.IgnoreQueryFilters()
            .Include(i => i.StatusChanges)
            .Where(i => i.TenantId == _tenantId && i.CustomerId == _customerId)
            .ToListAsync();
        Assert.Equal(3, erased.Count);
        Assert.All(
            erased,
            i =>
            {
                Assert.Equal(CustomerErasureAcknowledgement.ErasedDisplayName, i.Customer.Name);
                Assert.Null(i.Customer.Email);
                Assert.Null(i.Customer.Phone);
                Assert.Null(i.Customer.TaxId);
                Assert.Null(i.Customer.Billing);
                Assert.Null(i.Notes);
                Assert.Null(i.VoidReason);
                Assert.All(i.StatusChanges, s => Assert.Null(s.Reason));
                Assert.Equal("Tax preparation for Deleted client", Assert.Single(i.Lines).Description);
            }
        );
        Assert.Equal(12_500, erased.Single(i => i.InvoiceNumber == "INV-2026-90001").AmountPaid.AmountCents);

        var other = await check
            .Invoices.IgnoreQueryFilters()
            .SingleAsync(i => i.TenantId == _tenantId && i.CustomerId == _otherCustomerId);
        Assert.Equal("Jane Doe", other.Customer.Name);
        Assert.Equal("jane@example.com", other.Customer.Email);
        Assert.Equal("Jane Doe prefers cash", other.Notes);
        Assert.False(
            await check
                .CustomerAssignmentProjections.IgnoreQueryFilters()
                .AnyAsync(a => a.TenantId == _tenantId && a.CustomerId == _customerId && a.UserId != Guid.Empty)
        );
    }

    [Fact]
    public async Task A_late_assignment_snapshot_does_not_bring_the_client_back()
    {
        await using (var db = NewContext())
            await HandleAsync(db, attempt: 1);

        await using (var db = NewContext())
            await CustomerAssignmentsProjectionConsumer.Handle(
                new CustomerAssignmentsChangedIntegrationEvent
                {
                    TenantId = _tenantId,
                    CustomerId = _customerId,
                    AssigneeUserIds = [Guid.NewGuid()],
                    Version = DateTime.UtcNow.AddDays(1),
                },
                new CustomerAssignmentProjectionStore(db),
                db,
                new CorrelationContext(),
                CancellationToken.None
            );

        await using var check = NewContext();
        Assert.False(
            await check
                .Set<CustomerAssignmentProjection>()
                .IgnoreQueryFilters()
                .AnyAsync(a => a.TenantId == _tenantId && a.CustomerId == _customerId && a.UserId != Guid.Empty)
        );
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        await using var db = NewContext();
        await HandleAsync(db, attempt: 1);

        var retry = await HandleAsync(db, attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.AnonymizedRecords);
        Assert.Equal(0, retry.DeletedRecords);
    }

    [Fact]
    public async Task Platform_tenant_is_ignored()
    {
        await using var db = NewContext();

        var ack = await BillingCustomerErasureConsumer.Handle(
            Request(PlatformTenant.Id, 1),
            new BillingCustomerErasureParticipant(db),
            db,
            NullLogger<BillingCustomerErasureConsumer>.Instance,
            CancellationToken.None
        );

        Assert.Null(ack);
    }

    private Task<CustomerErasureStepCompletedIntegrationEvent?> HandleAsync(BillingDbContext db, int attempt) =>
        BillingCustomerErasureConsumer.Handle(
            Request(_tenantId, attempt),
            new BillingCustomerErasureParticipant(db),
            db,
            NullLogger<BillingCustomerErasureConsumer>.Instance,
            CancellationToken.None
        );

    private CustomerErasureRequestedIntegrationEvent Request(Guid tenantId, int attempt) =>
        new()
        {
            TenantId = tenantId,
            CustomerId = _customerId,
            ErasureId = _erasureId,
            RequestedByUserId = Actor,
            RequestedAtUtc = DateTime.UtcNow,
            Attempt = attempt,
        };

    private Invoice Draft(Guid customerId) =>
        Invoice
            .CreateDraft(
                _tenantId,
                Actor,
                new CustomerSnapshot(
                    customerId,
                    "Jane Doe",
                    "jane@example.com",
                    "+15555550100",
                    "123-45-6789",
                    new Address("1 Main St", null, "Austin", "TX", "78701", "US")
                ),
                "USD",
                [new DraftInvoiceLine("Tax preparation for Jane Doe", 1, 12_500, 0)],
                "Jane Doe prefers cash",
                DateTime.UtcNow
            )
            .Value;

    private Invoice Issued(Guid customerId, string number)
    {
        var invoice = Draft(customerId);
        Assert.True(
            invoice
                .Issue(InvoiceNumber.Create(number).Value, DateTime.UtcNow, DateTime.UtcNow.AddDays(30), Actor)
                .IsSuccess
        );
        return invoice;
    }

    private BillingDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer(database.ConnectionString).Options,
            new FixedTenant(_tenantId)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}

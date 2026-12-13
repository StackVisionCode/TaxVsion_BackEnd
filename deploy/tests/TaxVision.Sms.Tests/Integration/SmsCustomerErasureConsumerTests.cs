using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Sms.Application.Purge;
using TaxVision.Sms.Domain.Customers;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.OptOut;
using TaxVision.Sms.Domain.ValueObjects;
using TaxVision.Sms.Infrastructure.Persistence;
using TaxVision.Sms.Infrastructure.Persistence.Purge;

namespace TaxVision.Sms.Tests.Integration;

/// <summary>
/// PB-07 contra SQL real (base temporal): los SMS del cliente quedan sin cuerpo, nombre ni número; la baja (STOP)
/// se conserva con su número; los demás clientes y oficinas no cambian. Tenants propios de la prueba.
/// </summary>
public sealed class SmsCustomerErasureConsumerTests : IAsyncLifetime
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _otherTenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private readonly Guid _otherCustomer = Guid.NewGuid();
    private readonly string _phone = "+1555020" + Random.Shared.Next(1000, 9999);

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }

    private static SmsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<SmsDbContext>().UseSqlServer(SmsIntegrationDatabase.ConnectionString).Options,
            new NoTenant()
        );

    public async Task InitializeAsync()
    {
        await using var db = NewContext();
        db.SmsMessages.AddRange(
            Message(_tenant, _customer, "Hi Ana, your return is ready", "Ana Lopez", withMedia: true),
            Message(_tenant, _customer, "Ana, see you Monday", "Ana Lopez"),
            Message(_tenant, _otherCustomer, "Hi Bob", "Bob Smith"),
            Message(_otherTenant, _customer, "Hi other office", "Ana Lopez")
        );
        var stop = SmsOptOut.CreateSubscribed(_tenant, _customer, PhoneE164.Create(_phone).Value, DateTime.UtcNow);
        stop.OptOut("STOP", DateTime.UtcNow);
        db.SmsOptOuts.Add(stop);
        db.CustomerContactPolicyProjections.Add(CustomerContactPolicyProjection.Create(_tenant, _customer, true));
        db.CustomerAssignmentProjections.Add(
            CustomerAssignmentProjection.Create(_tenant, _customer, Guid.NewGuid(), DateTime.UtcNow)
        );
        db.CustomerAssignmentProjections.Add(
            CustomerAssignmentProjection.Create(_tenant, _otherCustomer, Guid.NewGuid(), DateTime.UtcNow)
        );
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        Guid[] tenants = [_tenant, _otherTenant];
        await db
            .SmsMedia.Where(m =>
                db.SmsMessages.IgnoreQueryFilters().Any(s => s.Id == m.SmsMessageId && tenants.Contains(s.TenantId))
            )
            .ExecuteDeleteAsync();
        await db.SmsMessages.IgnoreQueryFilters().Where(m => tenants.Contains(m.TenantId)).ExecuteDeleteAsync();
        await db.SmsOptOuts.IgnoreQueryFilters().Where(o => tenants.Contains(o.TenantId)).ExecuteDeleteAsync();
        await db
            .CustomerContactPolicyProjections.IgnoreQueryFilters()
            .Where(p => tenants.Contains(p.TenantId))
            .ExecuteDeleteAsync();
        await db
            .CustomerAssignmentProjections.IgnoreQueryFilters()
            .Where(p => tenants.Contains(p.TenantId))
            .ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Customer_messages_lose_body_name_and_number_but_stop_stays()
    {
        var ack = await EraseAsync(_tenant, _customer);

        Assert.NotNull(ack);
        Assert.Equal("Sms", ack.Service);
        Assert.Equal(2, ack.AnonymizedRecords);
        Assert.Contains("OptOut", ack.Retained);

        await using var db = NewContext();
        var erased = await db
            .SmsMessages.IgnoreQueryFilters()
            .Include(m => m.Media)
            .Where(m => m.TenantId == _tenant && m.CustomerId == _customer)
            .ToListAsync();
        Assert.All(
            erased,
            m =>
            {
                Assert.Equal("", m.Body);
                Assert.Null(m.RecipientName);
                Assert.Equal("", m.To);
                Assert.Empty(m.Media);
            }
        );

        var others = await db
            .SmsMessages.IgnoreQueryFilters()
            .Where(m => m.TenantId == _otherTenant || m.CustomerId == _otherCustomer)
            .ToListAsync();
        Assert.Equal(2, others.Count);
        Assert.All(others, m => Assert.NotEqual("", m.Body));

        var stop = await db.SmsOptOuts.IgnoreQueryFilters().SingleAsync(o => o.TenantId == _tenant);
        Assert.Equal(_phone, stop.PhoneE164);
        Assert.Equal(SmsOptOutStatus.OptedOut, stop.Status);

        Assert.False(
            await db.CustomerContactPolicyProjections.IgnoreQueryFilters().AnyAsync(p => p.TenantId == _tenant)
        );
        Assert.Equal(
            _otherCustomer,
            (
                await db
                    .CustomerAssignmentProjections.IgnoreQueryFilters()
                    .SingleAsync(p => p.TenantId == _tenant && p.UserId != Guid.Empty)
            ).CustomerId
        );
    }

    [Fact]
    public async Task A_late_assignment_snapshot_does_not_bring_the_client_back()
    {
        await EraseAsync(_tenant, _customer);

        await using (var db = NewContext())
            await CustomerAssignmentsProjectionConsumer.Handle(
                new CustomerAssignmentsChangedIntegrationEvent
                {
                    TenantId = _tenant,
                    CustomerId = _customer,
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
                .AnyAsync(a => a.TenantId == _tenant && a.CustomerId == _customer && a.UserId != Guid.Empty)
        );
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        await EraseAsync(_tenant, _customer);

        var retry = await EraseAsync(_tenant, _customer);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.AnonymizedRecords);
        Assert.Equal(0, retry.DeletedRecords);
    }

    [Fact]
    public async Task Platform_tenant_is_ignored()
    {
        Assert.Null(await EraseAsync(PlatformTenant.Id, _customer));
    }

    private static async Task<CustomerErasureStepCompletedIntegrationEvent?> EraseAsync(Guid tenant, Guid customer)
    {
        await using var db = NewContext();
        return await SmsCustomerErasureConsumer.Handle(
            new CustomerErasureRequestedIntegrationEvent
            {
                TenantId = tenant,
                CustomerId = customer,
                ErasureId = Guid.NewGuid(),
                RequestedByUserId = Guid.NewGuid(),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new SmsCustomerErasureParticipant(db),
            db,
            NullLogger<SmsCustomerErasureConsumer>.Instance,
            CancellationToken.None
        );
    }

    private SmsMessage Message(Guid tenant, Guid customer, string body, string name, bool withMedia = false) =>
        SmsMessage
            .Create(
                tenant,
                customer,
                PhoneE164.Create(_phone).Value,
                SmsBody.Create(body).Value,
                Guid.NewGuid().ToString("N"),
                Guid.NewGuid().ToString("N"),
                Guid.NewGuid(),
                "fake",
                null,
                withMedia ? [new SmsMediaInput("https://media.example/1.jpg", "image/jpeg", "1.jpg", 10)] : [],
                DateTime.UtcNow,
                recipientName: name
            )
            .Value;
}

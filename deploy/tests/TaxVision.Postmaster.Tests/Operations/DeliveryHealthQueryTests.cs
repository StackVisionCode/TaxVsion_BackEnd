using System.Text.Json;
using TaxVision.Postmaster.Application.Operations;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Domain.Suppression;
using TaxVision.Postmaster.Infrastructure.Persistence;
using TaxVision.Postmaster.Infrastructure.Persistence.Operations;

namespace TaxVision.Postmaster.Tests.Operations;

/// <summary>V2-F8-L06: rebotes, quejas, supresiones y «sin confirmar» por oficina y globales, solo conteos.</summary>
public sealed class DeliveryHealthQueryTests
{
    [Fact]
    public async Task Counts_by_office_and_globally()
    {
        await using var db = OperationsTestData.NewDb();
        var noisy = Guid.NewGuid();
        var quiet = Guid.NewGuid();
        await OperationsTestData.SentAsync(db, noisy, "a@client-mail.com", DeliveryOutcome.HardBounced);
        await OperationsTestData.SentAsync(db, noisy, "b@client-mail.com", DeliveryOutcome.SoftBounced);
        await OperationsTestData.SentAsync(db, noisy, "c@client-mail.com", DeliveryOutcome.Complained);
        await OperationsTestData.SentAsync(db, quiet, "d@client-mail.com", DeliveryOutcome.Delivered);
        await OperationsTestData.UnconfirmedAsync(db, quiet, "e@client-mail.com");
        await OperationsTestData.SuppressedAsync(db, noisy, "a@client-mail.com", SuppressionReason.HardBounce);
        await OperationsTestData.SuppressedAsync(db, noisy, "c@client-mail.com", SuppressionReason.Complaint);

        var overview = await HandleAsync(db);

        Assert.Equal(5, overview.Delivery.Messages);
        Assert.Equal(1, overview.Delivery.HardBounced);
        Assert.Equal(1, overview.Delivery.SoftBounced);
        Assert.Equal(1, overview.Delivery.Complained);
        Assert.Equal(1, overview.Delivery.Delivered);
        Assert.Equal(1, overview.Delivery.Unconfirmed);
        Assert.Equal(1, overview.Suppressions.HardBounce);
        Assert.Equal(1, overview.Suppressions.Complaint);

        // Lo que más necesita atención primero.
        Assert.Equal(noisy, overview.Tenants[0].TenantId);
        var quietRow = Assert.Single(overview.Tenants, t => t.TenantId == quiet);
        Assert.Equal(1, quietRow.Delivery.Unconfirmed);
        Assert.Equal(0, quietRow.Suppressions.HardBounce);
    }

    [Fact]
    public async Task Ignores_messages_outside_the_window()
    {
        await using var db = OperationsTestData.NewDb();
        await OperationsTestData.SentAsync(
            db,
            Guid.NewGuid(),
            "old@client-mail.com",
            DeliveryOutcome.HardBounced,
            queuedAt: OperationsTestData.Now.AddDays(-45)
        );

        var overview = await HandleAsync(db);

        Assert.Equal(0, overview.Delivery.Messages);
        Assert.Equal(0, overview.Delivery.HardBounced);
    }

    [Fact]
    public async Task Has_no_addresses()
    {
        await using var db = OperationsTestData.NewDb();
        await OperationsTestData.SentAsync(db, Guid.NewGuid(), "jane.doe@client-mail.com", DeliveryOutcome.HardBounced);
        await OperationsTestData.SuppressedAsync(
            db,
            Guid.NewGuid(),
            "john.roe@client-mail.com",
            SuppressionReason.Complaint
        );

        var json = JsonSerializer.Serialize(await HandleAsync(db));

        Assert.DoesNotContain("@", json);
    }

    private static Task<DeliveryHealthOverview> HandleAsync(PostmasterDbContext db) =>
        GetDeliveryHealthHandler.Handle(
            new GetDeliveryHealthQuery(),
            new PostmasterOperationsReader(db),
            OperationsTestData.Clock,
            CancellationToken.None
        );
}

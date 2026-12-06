using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Application.Operations;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Domain.Suppression;
using TaxVision.Postmaster.Infrastructure.Persistence.Operations;
using TaxVision.Postmaster.Infrastructure.Persistence.Repositories;
using TaxVision.Postmaster.Tests.Consumers;
using TaxVision.Postmaster.Tests.Operations;
using TaxVision.Postmaster.Tests.TestDoubles;

namespace TaxVision.Postmaster.Tests.Integration;

/// <summary>V2-F8-L06 en SQL Server: los conteos agrupados y el levantamiento de un rebote se traducen y guardan.</summary>
[Collection(PostmasterTemporaryDatabase.Collection)]
public sealed class PostmasterOperationsIntegrationTests : IAsyncLifetime
{
    private readonly PostmasterTemporaryDatabase _database = new("pmsops");
    private readonly Guid _tenantId = Guid.NewGuid();
    private static readonly DateTime From = OperationsTestData.Now.AddDays(-30);

    public Task InitializeAsync() => _database.CreateAsync();

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact(Timeout = 120_000)]
    public async Task Counts_bounces_complaints_suppressions_and_unconfirmed()
    {
        await using (var seed = _database.NewContext())
        {
            await OperationsTestData.SentAsync(
                seed,
                _tenantId,
                "jane.doe@client-mail.com",
                DeliveryOutcome.HardBounced
            );
            await OperationsTestData.SentAsync(seed, _tenantId, "angry@client-mail.com", DeliveryOutcome.Complained);
            await OperationsTestData.UnconfirmedAsync(seed, _tenantId, "late@client-mail.com");
            await OperationsTestData.SuppressedAsync(
                seed,
                _tenantId,
                "jane.doe@client-mail.com",
                SuppressionReason.HardBounce
            );
        }

        await using var db = _database.NewContext();
        var reader = new PostmasterOperationsReader(db);
        var overview = await reader.GetDeliveryHealthAsync(From, OperationsTestData.Now, 50, CancellationToken.None);
        var bounces = await reader.GetTenantBouncesAsync(
            _tenantId,
            From,
            OperationsTestData.Now,
            50,
            CancellationToken.None
        );
        var suppressions = await reader.ListTenantSuppressionsAsync(_tenantId, null, 1, 50, CancellationToken.None);
        await reader.ListSystemProvidersAsync(CancellationToken.None);

        var row = Assert.Single(overview.Tenants, t => t.TenantId == _tenantId);
        Assert.Equal(
            (3, 1, 1, 1),
            (row.Delivery.Messages, row.Delivery.HardBounced, row.Delivery.Complained, row.Delivery.Unconfirmed)
        );
        Assert.Equal(1, row.Suppressions.HardBounce);
        Assert.Equal((1, 1), (bounces.HardBounced, bounces.Complained));
        Assert.All(bounces.Recent, b => Assert.Contains("***@", b.MaskedRecipient));
        var entry = Assert.Single(suppressions);
        Assert.Equal(("j***@client-mail.com", true), (entry.MaskedAddress, entry.LiftableByOperator));
        Assert.NotEqual(Guid.Empty, entry.Id);
    }

    [Fact(Timeout = 120_000)]
    public async Task Lifting_a_bounce_removes_the_row()
    {
        Guid suppressionId;
        await using (var seed = _database.NewContext())
            suppressionId = (
                await OperationsTestData.SuppressedAsync(
                    seed,
                    _tenantId,
                    "jane.doe@client-mail.com",
                    SuppressionReason.HardBounce
                )
            ).Id;

        await using var db = _database.NewContext();
        var result = await LiftBounceSuppressionHandler.Handle(
            new LiftBounceSuppressionCommand(
                _tenantId,
                suppressionId,
                "Client fixed the mailbox (ticket 4512).",
                OperatorStamps.Operator
            ),
            new SuppressionListRepository(db),
            db,
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        await using var check = _database.NewContext();
        Assert.False(await check.SuppressionListEntries.AnyAsync(e => e.TenantId == _tenantId));
    }
}

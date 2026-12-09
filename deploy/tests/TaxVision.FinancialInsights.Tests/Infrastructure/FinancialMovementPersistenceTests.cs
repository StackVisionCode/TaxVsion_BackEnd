using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Infrastructure.Persistence;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Infrastructure;

public sealed class FinancialMovementPersistenceTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Editor = Guid.NewGuid();

    [Fact]
    public async Task Two_edits_at_once_leave_one_winner_and_a_conflict_for_the_other()
    {
        var database = Guid.NewGuid().ToString();
        await using var first = Context(database);
        await using var second = Context(database);
        var movement = FinancialMovement
            .Create(
                Tenant,
                Guid.NewGuid(),
                Guid.NewGuid(),
                new DateOnly(2026, 1, 15),
                "Coffee",
                5m,
                "USD",
                "debit",
                "Meals",
                1
            )
            .Value;
        first.FinancialMovements.Add(movement);
        await first.SaveChangesAsync();

        var loser = await second.FinancialMovements.SingleAsync(m => m.Id == movement.Id);
        movement.Correct(new MovementCorrection(Description: "Winner"), 0, Editor, DateTime.UtcNow);
        await first.SaveChangesAsync();
        loser.Correct(new MovementCorrection(Description: "Loser"), 0, Editor, DateTime.UtcNow);

        var conflict = await Assert.ThrowsAsync<ConflictException>(() => second.SaveChangesAsync());

        Assert.Equal("Persistence.ConcurrencyConflict", conflict.Code);
        await using var reader = Context(database);
        Assert.Equal("Winner", (await reader.FinancialMovements.SingleAsync()).Description);
    }

    [Fact]
    public void The_history_has_its_own_table_and_the_old_flag_is_no_longer_a_column()
    {
        using var db = Context(Guid.NewGuid().ToString());
        var movement = db.Model.FindEntityType(typeof(FinancialMovement))!;
        var change = db.Model.FindEntityType(typeof(FinancialMovementChange))!;

        Assert.True(movement.FindProperty(nameof(FinancialMovement.Version))!.IsConcurrencyToken);
        Assert.Null(movement.FindProperty(nameof(FinancialMovement.RequiresReview)));
        Assert.Equal("FinancialMovementChanges", change.GetTableName());
        Assert.Contains(
            change.GetIndexes(),
            i => i.Properties.Select(p => p.Name).SequenceEqual(["TenantId", "MovementId"])
        );
    }

    private static FinancialInsightsDbContext Context(string database) =>
        new(
            new DbContextOptionsBuilder<FinancialInsightsDbContext>().UseInMemoryDatabase(database).Options,
            new TestTenantContext(Tenant)
        );
}

using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Tests.Integration;

/// <summary>Dos correcciones a la vez contra SQL Server real: gana una y la otra no deja historial a medias.</summary>
public sealed class FinancialMovementConcurrencyIntegrationTests : IAsyncLifetime
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _editor = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        await db.FinancialMovementChanges.IgnoreQueryFilters().Where(c => c.TenantId == _tenant).ExecuteDeleteAsync();
        await db.FinancialMovements.IgnoreQueryFilters().Where(m => m.TenantId == _tenant).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task The_loser_gets_a_conflict_and_leaves_no_history()
    {
        await using var first = FinancialInsightsIntegrationDatabase.NewContext();
        await using var second = FinancialInsightsIntegrationDatabase.NewContext();
        var movement = FinancialMovement
            .Create(
                _tenant,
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

        var loser = await second.FinancialMovements.IgnoreQueryFilters().SingleAsync(m => m.Id == movement.Id);
        movement.Correct(new MovementCorrection(Description: "Winner"), 0, _editor, DateTime.UtcNow);
        await first.SaveChangesAsync();
        loser.Correct(new MovementCorrection(Amount: 9m, Reason: "Wrong digit"), 0, _editor, DateTime.UtcNow);

        var conflict = await Assert.ThrowsAsync<ConflictException>(() => second.SaveChangesAsync());

        Assert.Equal("Persistence.ConcurrencyConflict", conflict.Code);
        await using var reader = FinancialInsightsIntegrationDatabase.NewContext();
        var saved = await reader.FinancialMovements.IgnoreQueryFilters().SingleAsync(m => m.Id == movement.Id);
        Assert.Equal("Winner", saved.Description);
        Assert.Equal(5m, saved.Amount);
        Assert.Equal(MovementReviewStatus.Reviewed, saved.ReviewStatus);
        Assert.Equal(1, saved.Version);
        var history = await reader
            .FinancialMovementChanges.IgnoreQueryFilters()
            .Where(c => c.MovementId == movement.Id)
            .Select(c => c.Field)
            .ToListAsync();
        Assert.Equal([MovementFields.Description, MovementFields.Status], history.Order().ToArray());
    }
}

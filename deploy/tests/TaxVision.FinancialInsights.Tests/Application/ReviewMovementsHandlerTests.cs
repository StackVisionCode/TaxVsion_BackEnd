using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Application.Imports.Commands;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Application;

public sealed class ReviewMovementsHandlerTests
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _assigned = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly Guid _user = Guid.NewGuid();

    [Fact]
    public async Task Marks_every_selected_movement_and_skips_the_ones_already_there()
    {
        await using var h = await Seeded();
        var first = await Movement(h, _assigned);
        var second = await Movement(h, _other);
        second.Review(MovementReviewStatus.Reviewed, null, _user, DateTime.UtcNow);
        await h.Db.SaveChangesAsync();

        var result = await Review(h, [first.Id, second.Id], MovementReviewStatus.Reviewed);

        Assert.Equal(2, result.Value.Count);
        Assert.All(result.Value, view => Assert.Equal(MovementReviewStatus.Reviewed, view.ReviewStatus));
        Assert.All(result.Value, view => Assert.Equal(1, view.Version));
        Assert.Equal(2, await h.Db.FinancialMovementChanges.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task Selection_must_be_one_to_two_hundred_distinct_movements()
    {
        await using var h = await Seeded();
        var movement = await Movement(h, _assigned);

        foreach (
            var ids in new IReadOnlyList<Guid>?[]
            {
                null,
                [],
                [movement.Id, movement.Id],
                [Guid.Empty],
                Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToArray(),
            }
        )
            Assert.Equal(
                "Import.Movement.InvalidSelection",
                (await Review(h, ids, MovementReviewStatus.Reviewed)).Error.Code
            );
    }

    [Fact]
    public async Task One_hidden_or_missing_movement_stops_the_whole_change()
    {
        await using var h = await Seeded();
        await h.AssignAsync(_assigned, _user);
        var visible = await Movement(h, _assigned);
        var hidden = await Movement(h, _other);

        var withHidden = await Review(h, [visible.Id, hidden.Id], MovementReviewStatus.Reviewed, canViewAll: false);
        var withMissing = await Review(h, [visible.Id, Guid.NewGuid()], MovementReviewStatus.Reviewed);

        Assert.Equal("Import.Movement.NotFound", withHidden.Error.Code);
        Assert.Equal("Import.Movement.NotFound", withMissing.Error.Code);
        Assert.Equal(MovementReviewStatus.NeedsReview, visible.ReviewStatus);
        Assert.Empty(await h.Db.FinancialMovementChanges.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task Excluding_several_needs_a_reason_and_keeps_it_on_each_row()
    {
        await using var h = await Seeded();
        var first = await Movement(h, _assigned);
        var second = await Movement(h, _assigned);

        var missing = await Review(h, [first.Id, second.Id], MovementReviewStatus.Excluded);
        Assert.Equal("Import.Movement.ReasonRequired", missing.Error.Code);
        Assert.Equal(MovementReviewStatus.NeedsReview, first.ReviewStatus);

        var excluded = await Review(h, [first.Id, second.Id], MovementReviewStatus.Excluded, reason: "Duplicates");

        Assert.True(excluded.IsSuccess);
        var saved = await h.Db.FinancialMovementChanges.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        Assert.Equal(2, saved.Count);
        Assert.All(saved, c => Assert.Equal("Duplicates", c.Reason));
    }

    private async Task<FinancialTestHarness> Seeded()
    {
        var h = new FinancialTestHarness(_tenant);
        await h.SeedTenantAsync();
        await h.SeedCustomerAsync(_assigned, name: "Assigned client");
        await h.SeedCustomerAsync(_other, name: "Other client");
        return h;
    }

    private async Task<FinancialMovement> Movement(FinancialTestHarness h, Guid customer)
    {
        var movement = FinancialMovement
            .Create(
                _tenant,
                customer,
                Guid.NewGuid(),
                new DateOnly(2026, 1, 15),
                "Coffee shop",
                12.5m,
                "USD",
                "debit",
                "Meals",
                1
            )
            .Value;
        h.Movements.Add(movement);
        await h.Db.SaveChangesAsync();
        return movement;
    }

    private Task<Result<IReadOnlyList<FinancialMovementView>>> Review(
        FinancialTestHarness h,
        IReadOnlyList<Guid>? ids,
        MovementReviewStatus status,
        string? reason = null,
        bool canViewAll = true
    ) =>
        ReviewMovementsHandler.Handle(
            new ReviewMovementsCommand(_tenant, _user, ids, status, reason, canViewAll),
            h.Movements,
            h.Access,
            h.Db,
            h.Visibility,
            TimeProvider.System,
            CancellationToken.None
        );
}

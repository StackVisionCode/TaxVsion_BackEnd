using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Application.Imports.Commands;
using TaxVision.FinancialInsights.Application.Imports.Queries;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Application;

public sealed class CorrectMovementHandlerTests
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _assigned = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly Guid _user = Guid.NewGuid();

    [Fact]
    public async Task Correction_is_saved_with_its_history_and_returns_the_new_version()
    {
        await using var h = await Seeded();
        var movement = await Movement(h, _assigned);

        var result = await Correct(h, movement.Id, 0, new MovementCorrection(Description: "Team lunch"));

        Assert.True(result.IsSuccess);
        Assert.Equal("Team lunch", result.Value.Description);
        Assert.Equal(MovementReviewStatus.Reviewed, result.Value.ReviewStatus);
        Assert.False(result.Value.RequiresReview);
        Assert.Equal(1, result.Value.Version);
        Assert.Equal(_user, result.Value.LastEditedBy);
        var saved = await h.Db.FinancialMovementChanges.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        Assert.Equal([MovementFields.Description, MovementFields.Status], saved.Select(c => c.Field).Order().ToArray());
        Assert.All(saved, c => Assert.Equal(_tenant, c.TenantId));
    }

    [Fact]
    public async Task Amounts_travel_in_the_same_command_with_their_reason()
    {
        await using var h = await Seeded();
        var movement = await Movement(h, _assigned);

        var result = await Correct(
            h,
            movement.Id,
            0,
            new MovementCorrection(Amount: 45.1m, Reason: "Bank statement shows 45.10")
        );

        Assert.Equal(45.1m, result.Value.Amount);
        Assert.Equal(
            "Import.Movement.ReasonRequired",
            (await Correct(h, movement.Id, 1, new MovementCorrection(Amount: 50m))).Error.Code
        );
    }

    [Fact]
    public async Task Only_staff_who_can_see_the_client_can_correct_its_movements()
    {
        await using var h = await Seeded();
        await h.AssignAsync(_assigned, _user);
        var visible = await Movement(h, _assigned);
        var hidden = await Movement(h, _other);
        var correction = new MovementCorrection(Description: "Team lunch");

        Assert.True((await Correct(h, visible.Id, 0, correction, canViewAll: false)).IsSuccess);
        Assert.Equal(
            "Import.Movement.NotFound",
            (await Correct(h, hidden.Id, 0, correction, canViewAll: false)).Error.Code
        );
        Assert.Equal("Coffee shop", hidden.Description);
        Assert.True((await Correct(h, hidden.Id, 0, correction, canViewAll: true)).IsSuccess);
    }

    [Fact]
    public async Task Another_office_an_unknown_id_or_an_inactive_client_answer_not_found()
    {
        await using var h = await Seeded();
        var inactive = Guid.NewGuid();
        await h.SeedCustomerAsync(inactive, active: false);
        var movement = await Movement(h, _assigned);
        var archived = await Movement(h, inactive);
        var correction = new MovementCorrection(Description: "Team lunch");

        var fromAnotherOffice = await CorrectMovementHandler.Handle(
            new CorrectMovementCommand(Guid.NewGuid(), _user, movement.Id, 0, correction, true),
            h.Movements,
            h.Access,
            h.Categories,
            h.Db,
            h.Visibility,
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.Equal("Import.Movement.NotFound", fromAnotherOffice.Error.Code);
        Assert.Equal("Import.Movement.NotFound", (await Correct(h, Guid.NewGuid(), 0, correction)).Error.Code);
        Assert.Equal("Import.Movement.NotFound", (await Correct(h, archived.Id, 0, correction)).Error.Code);
        Assert.Equal("Coffee shop", movement.Description);
        Assert.Empty(await h.Db.FinancialMovementChanges.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_stale_version_saves_nothing()
    {
        await using var h = await Seeded();
        var movement = await Movement(h, _assigned);
        await Correct(h, movement.Id, 0, new MovementCorrection(Description: "First"));

        var stale = await Correct(h, movement.Id, 0, new MovementCorrection(Description: "Second"));

        Assert.Equal("Import.Movement.VersionConflict", stale.Error.Code);
        Assert.Equal(2, await h.Db.FinancialMovementChanges.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task History_is_newest_first_and_follows_client_visibility()
    {
        await using var h = await Seeded();
        var movement = await Movement(h, _assigned);
        await Correct(h, movement.Id, 0, new MovementCorrection(Description: "Team lunch"));
        await Task.Delay(20);
        await Correct(h, movement.Id, 1, new MovementCorrection(Amount: 30m, Reason: "Wrong digit"));

        var history = await History(h, movement.Id, canViewAll: true);

        Assert.Equal(3, history.Value.Count);
        Assert.Equal(MovementFields.Amount, history.Value[0].Field);
        Assert.Equal("Wrong digit", history.Value[0].Reason);
        Assert.Equal(_user, history.Value[0].ChangedBy);
        Assert.True(history.Value[0].ChangedAtUtc >= history.Value[^1].ChangedAtUtc);
        Assert.Equal("Import.Movement.NotFound", (await History(h, movement.Id, canViewAll: false)).Error.Code);
        Assert.Equal("Import.Movement.NotFound", (await History(h, Guid.NewGuid(), canViewAll: true)).Error.Code);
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

    private Task<Result<FinancialMovementView>> Correct(
        FinancialTestHarness h,
        Guid movementId,
        long expectedVersion,
        MovementCorrection correction,
        bool canViewAll = true
    ) =>
        CorrectMovementHandler.Handle(
            new CorrectMovementCommand(_tenant, _user, movementId, expectedVersion, correction, canViewAll),
            h.Movements,
            h.Access,
            h.Categories,
            h.Db,
            h.Visibility,
            TimeProvider.System,
            CancellationToken.None
        );

    private Task<Result<IReadOnlyList<FinancialMovementChangeView>>> History(
        FinancialTestHarness h,
        Guid movementId,
        bool canViewAll
    ) =>
        GetMovementHistoryHandler.Handle(
            new GetMovementHistoryQuery(_tenant, _user, movementId, canViewAll),
            h.Movements,
            h.Access,
            h.Visibility,
            CancellationToken.None
        );
}

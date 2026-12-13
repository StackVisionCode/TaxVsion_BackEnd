using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Imports.Commands;
using TaxVision.FinancialInsights.Application.Imports.Queries;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Application;

// D-57 (PB-09): al borrar un estado de cuenta, el CRM pregunta si también se borran sus movimientos.
public sealed class FileMovementsHandlerTests
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _assigned = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly Guid _user = Guid.NewGuid();

    [Fact]
    public async Task Counts_the_movements_taken_from_a_file()
    {
        await using var h = await Seeded();
        var file = Guid.NewGuid();
        var document = await Statement(h, _assigned, file);
        await Movement(h, _assigned, document);
        await Movement(h, _assigned, document);
        await Movement(h, _assigned, await Statement(h, _assigned, Guid.NewGuid()));

        var view = await Count(h, file);

        Assert.Equal(2, view.MovementCount);
    }

    [Fact]
    public async Task Deletes_only_the_movements_of_that_file_and_their_history()
    {
        await using var h = await Seeded();
        var file = Guid.NewGuid();
        var document = await Statement(h, _assigned, file);
        var first = await Movement(h, _assigned, document);
        first.Review(MovementReviewStatus.Reviewed, null, _user, DateTime.UtcNow);
        await h.Db.SaveChangesAsync();
        await Movement(h, _assigned, document);
        var kept = await Movement(h, _assigned, await Statement(h, _assigned, Guid.NewGuid()));

        var result = await Delete(h, file);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.MovementCount);
        var left = await h.Db.FinancialMovements.IgnoreQueryFilters().Select(m => m.Id).ToListAsync();
        Assert.Equal([kept.Id], left);
        Assert.Empty(await h.Db.FinancialMovementChanges.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_hidden_client_answers_as_if_the_file_had_no_movements()
    {
        await using var h = await Seeded();
        await h.AssignAsync(_assigned, _user);
        var file = Guid.NewGuid();
        await Movement(h, _other, await Statement(h, _other, file));

        var view = await Count(h, file, canViewAll: false);
        var deleted = await Delete(h, file, canViewAll: false);

        Assert.Equal(0, view.MovementCount);
        Assert.Equal("Import.Movement.NotFound", deleted.Error.Code);
        Assert.Single(await h.Db.FinancialMovements.IgnoreQueryFilters().ToListAsync());
    }

    private async Task<FinancialTestHarness> Seeded()
    {
        var h = new FinancialTestHarness(_tenant);
        await h.SeedTenantAsync();
        await h.SeedCustomerAsync(_assigned, name: "Assigned client");
        await h.SeedCustomerAsync(_other, name: "Other client");
        return h;
    }

    private async Task<Guid> Statement(FinancialTestHarness h, Guid customer, Guid fileId)
    {
        var batch = ImportBatch.Create(_tenant, customer, _user, [fileId]).Value;
        h.Db.ImportBatches.Add(batch);
        await h.Db.SaveChangesAsync();
        return batch.Documents.Single().Id;
    }

    private async Task<FinancialMovement> Movement(FinancialTestHarness h, Guid customer, Guid documentId)
    {
        var movement = FinancialMovement
            .Create(
                _tenant,
                customer,
                documentId,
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

    private Task<FileMovementsView> Count(FinancialTestHarness h, Guid fileId, bool canViewAll = true) =>
        GetFileMovementsHandler.Handle(
            new GetFileMovementsQuery(_tenant, _user, fileId, canViewAll),
            h.Movements,
            h.Access,
            h.Visibility,
            CancellationToken.None
        );

    private Task<BuildingBlocks.Results.Result<FileMovementsView>> Delete(
        FinancialTestHarness h,
        Guid fileId,
        bool canViewAll = true
    ) =>
        DeleteFileMovementsHandler.Handle(
            new DeleteFileMovementsCommand(_tenant, _user, fileId, canViewAll),
            h.Movements,
            h.Access,
            h.Db,
            h.Visibility,
            CancellationToken.None
        );
}

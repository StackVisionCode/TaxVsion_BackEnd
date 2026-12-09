using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Api.Controllers;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Application.Imports.Commands;
using TaxVision.FinancialInsights.Application.Imports.Queries;
using TaxVision.FinancialInsights.Application.Platform;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Application;

/// <summary>Categorías propias de la oficina: se crean al revisar, se eligen a mano y nunca se borran.</summary>
public sealed class OfficeCategoryHandlerTests
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private readonly Guid _user = Guid.NewGuid();

    [Fact]
    public async Task A_new_category_is_offered_to_its_office_only_and_repeating_it_returns_the_same()
    {
        await using var h = await Seeded();

        var created = await Create(h, " Dog  Walking ");
        var repeated = await Create(h, "dog walking");
        await Create(h, "Art Supplies");

        Assert.Equal("Dog Walking", created.Value.Name);
        Assert.Equal(created.Value.Id, repeated.Value.Id);
        Assert.Equal(["Art Supplies", "Dog Walking"], (await List(h, _tenant)).Select(c => c.Name).ToArray());
        Assert.Empty(await List(h, Guid.NewGuid()));
        Assert.Equal("Import.Category.Reserved", (await Create(h, "Rent")).Error.Code);
        Assert.Equal("Import.Category.InvalidName", (await Create(h, "#")).Error.Code);
    }

    [Fact]
    public async Task The_limit_per_office_comes_from_the_platform_policy()
    {
        await using var h = await Seeded();
        Assert.True((await SetLimit(h, 2, "Pilot offices")).IsSuccess);
        var first = await Create(h, "One more");
        await Create(h, "Two more");

        var over = await Create(h, "Three more");
        await Archive(h, first.Value.Id);
        var afterRoom = await Create(h, "Three more");

        Assert.Equal("Import.Category.LimitReached", over.Error.Code);
        Assert.True(afterRoom.IsSuccess);
        // Recuperar una archivada también ocupa sitio.
        Assert.Equal("Import.Category.LimitReached", (await Create(h, "One more")).Error.Code);
    }

    [Fact]
    public async Task An_archived_category_stops_being_offered_but_its_movements_keep_it()
    {
        await using var h = await Seeded();
        var category = (await Create(h, "Dog Walking")).Value;
        var movement = await Movement(h, "Pet sitter");
        var other = await Movement(h, "Kennel");
        Assert.True((await Correct(h, movement.Id, "dog walking")).IsSuccess);

        Assert.True((await Archive(h, category.Id)).IsSuccess);
        Assert.True((await Archive(h, category.Id)).IsSuccess);
        var afterArchive = await Correct(h, other.Id, "Dog Walking");
        var offered = await List(h, _tenant);
        var restored = await Create(h, "Dog walking");

        Assert.Empty(offered);
        Assert.Equal("Import.Movement.InvalidCategory", afterArchive.Error.Code);
        Assert.Equal(
            "#Dog Walking",
            (await h.Db.FinancialMovements.SingleAsync(m => m.Id == movement.Id)).SuggestedCategory
        );
        Assert.Equal(category.Id, restored.Value.Id);
        Assert.Equal("Import.Category.NotFound", (await Archive(h, Guid.NewGuid())).Error.Code);
    }

    [Fact]
    public async Task Movements_with_an_office_category_are_read_filtered_and_totalled_by_its_name()
    {
        await using var h = await Seeded();
        await Create(h, "Dog Walking");
        var sitter = await Movement(h, "Pet sitter");
        await Movement(h, "Coffee shop");
        var mystery = await Movement(h, "Mystery");
        h.Db.Entry(mystery).Property(m => m.SuggestedCategory).CurrentValue = "Something the model made up";
        await h.Db.SaveChangesAsync();

        var corrected = await Correct(h, sitter.Id, "Dog Walking");

        Assert.Equal("Dog Walking", corrected.Value.SuggestedCategory);
        Assert.Equal(["Pet sitter"], await Found(h, new CustomerMovementFilter(Category: "dog walking")));
        Assert.Equal(["Mystery"], await Found(h, new CustomerMovementFilter(Category: "Uncategorized")));
        Assert.Equal(["Pet sitter"], await Found(h, new CustomerMovementFilter(Search: "walking")));
        Assert.Empty(await Found(h, new CustomerMovementFilter(Category: "Never created")));
        var summary = await GetCustomerInsightsSummaryHandler.Handle(
            new GetCustomerInsightsSummaryQuery(_tenant, _user, _customer, true, new CustomerMovementFilter()),
            h.Insights,
            h.Access,
            h.Visibility,
            CancellationToken.None
        );
        Assert.Equal(
            ["Dog Walking", "Meals", "Uncategorized"],
            summary.Value.Currencies.Single().Categories.Select(c => c.Category).Order().ToArray()
        );
    }

    [Fact]
    public async Task The_operator_changes_the_limit_with_a_reason_and_it_is_audited_after_saving()
    {
        await using var h = await Seeded();
        var initial = await GetOfficeCategoryPolicyHandler.Handle(new(), h.CategoryPolicies, default);

        var noReason = await SetLimit(h, 40, " ");
        var outOfRange = await SetLimit(h, 500, "Far too many categories");
        var changed = await SetLimit(h, 40, "Larger offices asked for it");
        h.Published.Published.Clear();
        var same = await SetLimit(h, 40, "The same limit again");

        Assert.Equal((30, 200), (initial.Limit, initial.MaxLimit));
        Assert.True(noReason.IsFailure);
        Assert.Equal("OfficeCategoryPolicy.InvalidLimit", outOfRange.Error.Code);
        Assert.Equal(40, changed.Value.Limit);
        Assert.Equal(40, (await h.Db.OfficeCategoryPolicies.SingleAsync()).Limit);
        Assert.Equal(40, same.Value.Limit);
        Assert.Empty(h.Published.Published);
    }

    [Fact]
    public void Creating_and_archiving_need_the_edit_permission_and_the_limit_a_platform_one()
    {
        Assert.Equal(
            [FinancialInsightsPermissions.View],
            Permissions<FinancialMovementsController>("OfficeCategories")
        );
        Assert.Equal(
            [FinancialInsightsPermissions.MovementsEdit],
            Permissions<FinancialMovementsController>("CreateOfficeCategory")
        );
        Assert.Equal(
            [FinancialInsightsPermissions.MovementsEdit],
            Permissions<FinancialMovementsController>("ArchiveOfficeCategory")
        );
        Assert.Equal([PlatformPermissions.ConfigRead], Permissions<FinancialAdminController>("OfficeCategoryPolicy"));
        Assert.Equal(
            [PlatformPermissions.QuotaPolicyManage],
            Permissions<FinancialAdminController>("SetOfficeCategoryLimit")
        );
    }

    private async Task<FinancialTestHarness> Seeded()
    {
        var h = new FinancialTestHarness(_tenant);
        await h.SeedTenantAsync();
        await h.SeedCustomerAsync(_customer);
        return h;
    }

    private async Task<FinancialMovement> Movement(FinancialTestHarness h, string description)
    {
        var movement = FinancialMovement
            .Create(
                _tenant,
                _customer,
                Guid.NewGuid(),
                new DateOnly(2026, 1, 15),
                description,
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

    private Task<Result<OfficeCategoryView>> Create(FinancialTestHarness h, string name) =>
        CreateOfficeCategoryHandler.Handle(
            new CreateOfficeCategoryCommand(_tenant, _user, name),
            h.Categories,
            h.CategoryPolicies,
            h.Db,
            TimeProvider.System,
            CancellationToken.None
        );

    private Task<Result> Archive(FinancialTestHarness h, Guid id) =>
        ArchiveOfficeCategoryHandler.Handle(
            new ArchiveOfficeCategoryCommand(_tenant, _user, id),
            h.Categories,
            h.Db,
            TimeProvider.System,
            CancellationToken.None
        );

    private static Task<IReadOnlyList<OfficeCategoryView>> List(FinancialTestHarness h, Guid tenant) =>
        ListOfficeCategoriesHandler.Handle(new ListOfficeCategoriesQuery(tenant), h.Categories, CancellationToken.None);

    private async Task<Result<FinancialMovementView>> Correct(FinancialTestHarness h, Guid movementId, string category)
    {
        var version = (await h.Db.FinancialMovements.SingleAsync(m => m.Id == movementId)).Version;
        return await CorrectMovementHandler.Handle(
            new CorrectMovementCommand(
                _tenant,
                _user,
                movementId,
                version,
                new MovementCorrection(Category: category),
                true
            ),
            h.Movements,
            h.Access,
            h.Categories,
            h.Db,
            h.Visibility,
            TimeProvider.System,
            CancellationToken.None
        );
    }

    private async Task<string[]> Found(FinancialTestHarness h, CustomerMovementFilter filter) =>
        (
            await ListCustomerMovementsHandler.Handle(
                new ListCustomerMovementsQuery(_tenant, _user, _customer, true, filter, "date", 1, 50),
                h.Insights,
                h.Access,
                h.Visibility,
                CancellationToken.None
            )
        )
            .Value.Items.Select(m => m.Description)
            .ToArray();

    private Task<Result<OfficeCategoryPolicyView>> SetLimit(FinancialTestHarness h, int limit, string reason) =>
        SetOfficeCategoryLimitHandler.Handle(
            new SetOfficeCategoryLimitCommand(limit, reason, _user),
            h.CategoryPolicies,
            h.Db,
            h.Bus,
            TimeProvider.System,
            CancellationToken.None
        );

    private static string[] Permissions<TController>(string action) =>
        typeof(TController)
            .GetMethod(action)!
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();
}

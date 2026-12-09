using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Application.Imports.Commands;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Application;

public sealed class CreateImportBatchHandlerTests
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private readonly Guid _user = Guid.NewGuid();

    [Fact]
    public async Task Assigned_staff_registers_ready_documents_from_local_projections()
    {
        await using var h = await ReadyHarness();
        await h.AssignAsync(_customer, _user);

        var result = await Create(h, Guid.NewGuid(), Guid.NewGuid());

        Assert.True(result.IsSuccess);
        Assert.All(result.Value.Documents, d => Assert.Equal(ImportDocumentStatus.Ready, d.Status));
        Assert.Equal(_user, result.Value.CreatedBy);
        Assert.Equal(2, await h.Db.ImportDocuments.CountAsync());
        Assert.Equal(0, h.Snapshots.Calls);
    }

    [Fact]
    public async Task Unassigned_customer_is_hidden_unless_the_user_sees_all_customers()
    {
        await using var h = await ReadyHarness();

        Assert.Equal("Import.CustomerNotFound", (await Create(h, Guid.NewGuid())).Error.Code);
        Assert.True((await Create(h, [Guid.NewGuid()], canViewAll: true)).IsSuccess);
    }

    [Fact]
    public async Task Visibility_can_be_turned_off_by_configuration()
    {
        await using var h = await ReadyHarness();
        h.Visibility = Options.Create(new FinancialCustomerVisibilityOptions { Enabled = false });

        Assert.True((await Create(h, Guid.NewGuid())).IsSuccess);
    }

    [Fact]
    public async Task Inactive_or_unknown_customer_and_inactive_tenant_are_refused()
    {
        await using var h = new FinancialTestHarness(_tenant);
        await h.SeedTenantAsync(active: false);
        await h.SeedCustomerAsync(_customer, active: false);

        Assert.Equal("Tenant.Inactive", (await Create(h, [Guid.NewGuid()], canViewAll: true)).Error.Code);

        await using var other = await ReadyHarness(customerActive: false);
        Assert.Equal("Import.CustomerNotFound", (await Create(other, [Guid.NewGuid()], canViewAll: true)).Error.Code);
        Assert.Equal(
            "Import.CustomerNotFound",
            (await CreateFor(other, Guid.NewGuid(), [Guid.NewGuid()], canViewAll: true)).Error.Code
        );
    }

    [Fact]
    public async Task Missing_entitlements_are_pulled_once_and_stored_with_the_monthly_quota()
    {
        await using var h = new FinancialTestHarness(_tenant);
        await h.SeedCustomerAsync(_customer);
        h.Snapshots.Snapshot = new TenantEntitlementsSnapshot("enterprise", 7, ["financial_insights"], 150);

        var result = await Create(h, [Guid.NewGuid()], canViewAll: true);

        Assert.True(result.IsSuccess);
        var row = await h.Db.TenantEntitlementsProjections.SingleAsync();
        Assert.Equal(7, row.RevisionNumber);
        Assert.Equal(150, row.DocumentsPerMonth);
        Assert.Contains(_tenant, h.Cache.Invalidated);

        Assert.True((await Create(h, [Guid.NewGuid()], canViewAll: true)).IsSuccess);
        Assert.Equal(1, h.Snapshots.Calls);
    }

    [Fact]
    public async Task Without_entitlements_the_import_is_not_accepted_for_a_worker_that_would_reject_it()
    {
        await using var h = new FinancialTestHarness(_tenant);
        await h.SeedCustomerAsync(_customer);

        var result = await Create(h, [Guid.NewGuid()], canViewAll: true);

        Assert.Equal("Import.EntitlementsUnavailable", result.Error.Code);
        Assert.Empty(await h.Db.ImportBatches.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task Module_disabled_in_the_projection_is_refused()
    {
        await using var h = new FinancialTestHarness(_tenant);
        await h.SeedTenantAsync(true, "documents");
        await h.SeedCustomerAsync(_customer);

        Assert.Equal("Financial.ModuleUnavailable", (await Create(h, [Guid.NewGuid()], canViewAll: true)).Error.Code);
    }

    [Fact]
    public async Task Files_must_be_available_and_not_registered_elsewhere()
    {
        await using var h = await ReadyHarness();
        var pending = Guid.NewGuid();
        var down = Guid.NewGuid();
        h.Files.Set(pending, ImportFileState.AwaitingScan);
        h.Files.Set(down, ImportFileState.Unavailable);

        var notEligible = await Create(h, [pending], canViewAll: true);
        Assert.Equal("Import.FileNotEligible", notEligible.Error.Code);
        Assert.Contains(pending.ToString(), notEligible.Error.Message);
        Assert.Equal("Import.FileStatusUnavailable", (await Create(h, [down], canViewAll: true)).Error.Code);

        var file = Guid.NewGuid();
        Assert.True((await Create(h, [file], canViewAll: true)).IsSuccess);
        Assert.Equal("Import.FileAlreadyRegistered", (await Create(h, [file], canViewAll: true)).Error.Code);
    }

    [Fact]
    public async Task Invalid_batch_is_rejected_before_any_upstream_call()
    {
        await using var h = await ReadyHarness();
        var file = Guid.NewGuid();

        Assert.Equal("Import.InvalidBatch", (await Create(h, [file, file], canViewAll: true)).Error.Code);
        Assert.Equal(0, h.Files.Calls);
    }

    [Fact]
    public async Task A_repeated_statement_is_skipped_and_the_rest_of_the_import_goes_on()
    {
        await using var h = await ReadyHarness();
        var other = Guid.NewGuid();
        await h.SeedCustomerAsync(other);
        var hash = new string('a', 64);
        Guid File(string content)
        {
            var id = Guid.NewGuid();
            h.Files.SetHash(id, content);
            return id;
        }

        Assert.True((await Create(h, [File(hash)], canViewAll: true)).IsSuccess);
        var fresh = Guid.NewGuid();
        var repeated = File(hash.ToUpperInvariant());
        var mixed = await Create(h, [fresh, repeated], canViewAll: true);
        var twin = File(new string('b', 64));
        var twins = await Create(h, [File(new string('b', 64)), twin], canViewAll: true);

        Assert.True(mixed.IsSuccess);
        var stored = await h.Db.ImportDocuments.IgnoreQueryFilters().ToDictionaryAsync(d => d.FileId);
        Assert.Equal(ImportDocumentStatus.Ready, stored[fresh].Status);
        Assert.Equal(ImportDocumentStatus.Rejected, stored[repeated].Status);
        Assert.Equal("DuplicateFile", stored[repeated].FailureReason);
        // Dos copias en la misma petición: entra la primera y se salta la segunda.
        Assert.True(twins.IsSuccess);
        Assert.Equal(ImportDocumentStatus.Rejected, stored[twin].Status);
        Assert.Equal(
            1,
            stored.Values.Count(d => d.ContentHash == new string('b', 64) && d.Status == ImportDocumentStatus.Ready)
        );
        // El mismo PDF sí vale para otro cliente, y un archivo sin hash conocido entra como antes.
        Assert.True((await CreateFor(h, other, [File(hash)], canViewAll: true)).IsSuccess);
        Assert.True((await Create(h, [Guid.NewGuid()], canViewAll: true)).IsSuccess);
    }

    [Fact]
    public async Task An_import_with_nothing_new_is_refused_and_leaves_no_batch()
    {
        await using var h = await ReadyHarness();
        var hash = new string('d', 64);
        var first = Guid.NewGuid();
        var copy = Guid.NewGuid();
        var another = Guid.NewGuid();
        foreach (var file in new[] { first, copy, another })
            h.Files.SetHash(file, hash);
        Assert.True((await Create(h, [first], canViewAll: true)).IsSuccess);
        h.Published.Published.Clear();

        var again = await Create(h, [copy, another], canViewAll: true);

        Assert.Equal("Import.FileAlreadyRegistered", again.Error.Code);
        Assert.Equal(1, await h.Db.ImportDocuments.IgnoreQueryFilters().CountAsync());
        Assert.Empty(h.Published.Published);
    }

    [Fact]
    public async Task Content_of_a_document_that_left_no_movements_can_be_sent_again()
    {
        await using var h = await ReadyHarness();
        var hash = new string('c', 64);
        var first = Guid.NewGuid();
        var copy = Guid.NewGuid();
        h.Files.SetHash(first, hash);
        h.Files.SetHash(copy, hash);
        var created = (await Create(h, [first], canViewAll: true)).Value;
        var batch = (await h.Batches.GetAsync(_tenant, created.Id))!;
        batch.StartProcessing(batch.Documents[0].Id);
        batch.FailDocument(batch.Documents[0].Id, "ProcessingError");
        await h.Db.SaveChangesAsync();

        Assert.True((await Create(h, [copy], canViewAll: true)).IsSuccess);
    }

    private async Task<FinancialTestHarness> ReadyHarness(bool customerActive = true)
    {
        var h = new FinancialTestHarness(_tenant);
        await h.SeedTenantAsync();
        await h.SeedCustomerAsync(_customer, customerActive);
        return h;
    }

    private Task<BuildingBlocks.Results.Result<ImportBatchView>> Create(FinancialTestHarness h, params Guid[] files) =>
        Create(h, files, canViewAll: false);

    private Task<BuildingBlocks.Results.Result<ImportBatchView>> Create(
        FinancialTestHarness h,
        Guid[] files,
        bool canViewAll
    ) => CreateFor(h, _customer, files, canViewAll);

    private Task<BuildingBlocks.Results.Result<ImportBatchView>> CreateFor(
        FinancialTestHarness h,
        Guid customer,
        Guid[] files,
        bool canViewAll
    ) =>
        CreateImportBatchHandler.Handle(
            new CreateImportBatchCommand(_tenant, _user, customer, files, canViewAll),
            h.Batches,
            h.Access,
            h.Entitlements,
            h.Files,
            h.Visibility,
            h.Bus,
            CancellationToken.None
        );
}

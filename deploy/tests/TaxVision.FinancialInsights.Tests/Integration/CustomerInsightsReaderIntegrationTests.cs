using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Imports.Queries;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Infrastructure.Persistence.Repositories;

namespace TaxVision.FinancialInsights.Tests.Integration;

/// <summary>Las consultas del análisis por cliente contra SQL Server real: sumas, agrupaciones, filtros y orden.</summary>
public sealed class CustomerInsightsReaderIntegrationTests : IAsyncLifetime
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private ImportBatch _batch = null!;

    public async Task InitializeAsync()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        _batch = ImportBatch.Create(_tenant, _customer, Guid.NewGuid(), [Guid.NewGuid(), Guid.NewGuid()]).Value;
        db.ImportBatches.Add(_batch);
        var first = _batch.Documents[0].Id;
        var second = _batch.Documents[1].Id;
        var excluded = Movement(first, new DateOnly(2026, 1, 9), 500m, "debit", "Meals", "Duplicate");
        excluded.Review(MovementReviewStatus.Excluded, "Duplicate", Guid.NewGuid(), DateTime.UtcNow);
        db.FinancialMovements.AddRange(
            Movement(first, new DateOnly(2026, 1, 5), 1000.10m, "credit", "Income", "Payroll"),
            Movement(first, new DateOnly(2026, 1, 5), 40.05m, "debit", "Meals", "Coffee Shop"),
            Movement(first, new DateOnly(2026, 1, 9), 59.95m, "debit", "Meals", "Restaurant"),
            Movement(second, new DateOnly(2026, 2, 3), 15m, "debit", "Travel", "Taxi"),
            Movement(second, new DateOnly(2026, 2, 3), 20m, "debit", "Travel", "Train", "EUR"),
            excluded
        );
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        await db.FinancialMovementChanges.IgnoreQueryFilters().Where(c => c.TenantId == _tenant).ExecuteDeleteAsync();
        await db.FinancialMovements.IgnoreQueryFilters().Where(m => m.TenantId == _tenant).ExecuteDeleteAsync();
        await db.ImportDocuments.IgnoreQueryFilters().Where(d => d.TenantId == _tenant).ExecuteDeleteAsync();
        await db.ImportBatches.IgnoreQueryFilters().Where(b => b.TenantId == _tenant).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Totals_are_added_in_the_database_without_the_excluded_rows()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var reader = new CustomerInsightsReader(db);
        var everything = new CustomerMovementFilter();

        var days = await reader.TotalsByDayAsync(_tenant, _customer, everything);
        var categories = await reader.TotalsByCategoryAsync(_tenant, _customer, everything);
        var statuses = await reader.CountByStatusAsync(_tenant, _customer, everything);
        var largest = await reader.ListLargestAsync(_tenant, _customer, everything, "USD", 2);
        var periods = await reader.ListPeriodsAsync(_tenant, _customer);
        var statements = await reader.ListStatementsAsync(_tenant, _customer);

        Assert.Equal(1000.10m, days.Where(d => d.Currency == "USD" && d.Direction == "credit").Sum(d => d.Total));
        Assert.Equal(115m, days.Where(d => d.Currency == "USD" && d.Direction == "debit").Sum(d => d.Total));
        Assert.Equal(20m, days.Single(d => d.Currency == "EUR").Total);
        Assert.Equal(100m, categories.Single(c => c.Category == "Meals").Total);
        Assert.Equal(2, categories.Single(c => c.Category == "Meals").Count);
        Assert.Equal(1, statuses.Single(s => s.Status == MovementReviewStatus.Excluded).Count);
        Assert.Equal(5, statuses.Single(s => s.Status == MovementReviewStatus.NeedsReview).Count);
        Assert.Equal([1000.10m, 59.95m], largest.Select(m => m.Amount).ToArray());
        Assert.Equal([(2026, 1, 4), (2026, 2, 2)], periods.Select(p => (p.Year, p.Month, p.MovementCount)).ToArray());
        var january = statements.Single(s => s.DocumentId == _batch.Documents[0].Id);
        Assert.Equal(4, january.MovementCount);
        Assert.Equal(new DateOnly(2026, 1, 5), january.FirstTransactionDate);
        Assert.Equal(new DateOnly(2026, 1, 9), january.LastTransactionDate);
        Assert.Equal(_batch.Id, january.BatchId);
        Assert.Equal(1, january.PagesRead);
    }

    [Fact]
    public async Task Filters_sorting_and_paging_run_in_the_database()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var reader = new CustomerInsightsReader(db);

        async Task<string[]> Found(CustomerMovementFilter filter, MovementSort? sort = null) =>
            (
                await reader.ListMovementsAsync(
                    _tenant,
                    _customer,
                    filter.Normalize().Value,
                    sort ?? new MovementSort(MovementSortField.Description, false),
                    1,
                    50
                )
            )
                .Items.Select(m => m.Description)
                .ToArray();

        Assert.Equal(["Coffee Shop"], await Found(new CustomerMovementFilter(Search: "COFFEE")));
        Assert.Equal(["Taxi", "Train"], await Found(new CustomerMovementFilter(Search: "trav")));
        Assert.Equal(["Restaurant"], await Found(new CustomerMovementFilter(Search: "59.95")));
        Assert.Equal(["Taxi", "Train"], await Found(new CustomerMovementFilter(DocumentId: _batch.Documents[1].Id)));
        Assert.Equal(6, (await Found(new CustomerMovementFilter(BatchId: _batch.Id))).Length);
        Assert.Empty(await Found(new CustomerMovementFilter(BatchId: Guid.NewGuid())));
        Assert.Equal(["Train"], await Found(new CustomerMovementFilter(Currency: "eur")));
        Assert.Equal(["Duplicate"], await Found(new CustomerMovementFilter(Status: MovementReviewStatus.Excluded)));
        Assert.Equal(["Payroll"], await Found(new CustomerMovementFilter(Direction: "credit")));
        Assert.Equal(
            ["Taxi", "Train"],
            await Found(new CustomerMovementFilter(From: new DateOnly(2026, 2, 1), To: new DateOnly(2026, 2, 28)))
        );
        Assert.Equal(
            ["Payroll", "Duplicate", "Restaurant"],
            (await Found(new CustomerMovementFilter(), new MovementSort(MovementSortField.Amount, true)))[..3]
        );

        var page = await reader.ListMovementsAsync(
            _tenant,
            _customer,
            new CustomerMovementFilter(),
            MovementSort.NewestFirst,
            2,
            4
        );
        Assert.Equal(6, page.TotalCount);
        Assert.Equal(2, page.Items.Count);
        Assert.Empty(
            (
                await reader.ListMovementsAsync(
                    Guid.NewGuid(),
                    _customer,
                    new CustomerMovementFilter(),
                    MovementSort.NewestFirst,
                    1,
                    50
                )
            ).Items
        );
    }

    [Fact]
    public async Task Account_filter_and_statement_details_come_from_the_document()
    {
        await using (var seed = FinancialInsightsIntegrationDatabase.NewContext())
        {
            var batch = await seed
                .ImportBatches.IgnoreQueryFilters()
                .Include(b => b.Documents)
                .SingleAsync(b => b.Id == _batch.Id);
            var second = batch.Documents.Single(d => d.Id == _batch.Documents[1].Id).Id;
            batch.MarkDocumentReady(second);
            batch.StartProcessing(second);
            batch.CompleteDocument(
                second,
                false,
                StatementDetails.Create(
                    "Chase",
                    "000123456789",
                    "savings",
                    new DateOnly(2026, 2, 1),
                    new DateOnly(2026, 2, 28)
                )
            );
            await seed.SaveChangesAsync();
        }
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var reader = new CustomerInsightsReader(db);
        var byText = new MovementSort(MovementSortField.Description, false);

        async Task<string[]> Found(string account) =>
            (
                await reader.ListMovementsAsync(
                    _tenant,
                    _customer,
                    new CustomerMovementFilter(Account: account).Normalize().Value,
                    byText,
                    1,
                    50
                )
            )
                .Items.Select(m => m.Description)
                .ToArray();
        var statement = (await reader.ListStatementsAsync(_tenant, _customer)).Single(s =>
            s.DocumentId == _batch.Documents[1].Id
        );

        Assert.Equal(["Taxi", "Train"], await Found("6789"));
        Assert.Equal(4, (await Found("unidentified")).Length);
        Assert.Empty(await Found("0000"));
        Assert.Equal("Chase", statement.InstitutionName);
        Assert.Equal("6789", statement.AccountLast4);
        Assert.Equal("savings", statement.AccountType);
        Assert.Equal(new DateOnly(2026, 2, 1), statement.StatementStart);
        Assert.Equal(new DateOnly(2026, 2, 28), statement.StatementEnd);
    }

    [Fact]
    public async Task Category_filter_and_totals_read_old_texts_as_their_category()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var document = _batch.Documents[1].Id;
        var plural = Movement(document, new DateOnly(2026, 3, 1), 7m, "debit", "Transfer", "Wire");
        var upper = Movement(document, new DateOnly(2026, 3, 2), 3m, "debit", "Transfer", "Zelle");
        var unknown = Movement(document, new DateOnly(2026, 3, 3), 1m, "debit", "Meals", "Mystery");
        var own = Movement(document, new DateOnly(2026, 3, 4), 4m, "debit", "Meals", "Kennel");
        db.FinancialMovements.AddRange(plural, upper, unknown, own);
        db.Entry(own).Property(m => m.SuggestedCategory).CurrentValue = MovementCategories.Own("Dog Walking");
        db.Entry(plural).Property(m => m.SuggestedCategory).CurrentValue = "Transfers";
        db.Entry(upper).Property(m => m.SuggestedCategory).CurrentValue = "BANK TRANSFER";
        db.Entry(unknown).Property(m => m.SuggestedCategory).CurrentValue = "Something the model made up";
        await db.SaveChangesAsync();
        var reader = new CustomerInsightsReader(db);
        var byDate = new MovementSort(MovementSortField.Date, false);

        async Task<string[]> Found(string category) =>
            (
                await reader.ListMovementsAsync(
                    _tenant,
                    _customer,
                    new CustomerMovementFilter(Category: category).Normalize().Value,
                    byDate,
                    1,
                    50
                )
            )
                .Items.Select(m => m.Description)
                .ToArray();
        var totals = await reader.TotalsByCategoryAsync(_tenant, _customer, new CustomerMovementFilter());

        Assert.Equal(["Wire", "Zelle"], await Found("Transfer"));
        // Una categoría propia de la oficina se filtra y se suma por su nombre, y no cuenta como sin categoría.
        Assert.Equal(["Kennel"], await Found("dog walking"));
        Assert.Equal(["Mystery"], await Found("Uncategorized"));
        Assert.Equal(4m, totals.Where(t => t.Category == "Dog Walking").Sum(t => t.Total));
        Assert.Equal(10m, totals.Where(t => t.Category == "Transfer").Sum(t => t.Total));
        Assert.Equal(1m, totals.Where(t => t.Category == "Uncategorized").Sum(t => t.Total));
        Assert.DoesNotContain(totals, t => t.Category == "Transfers");
    }

    [Fact]
    public async Task Possible_duplicates_are_found_in_the_database_across_statements_only()
    {
        await using (var seed = FinancialInsightsIntegrationDatabase.NewContext())
        {
            // Mismo día, monto, sentido, moneda y texto (sin mirar mayúsculas) en el otro estado de cuenta.
            seed.FinancialMovements.AddRange(
                Movement(_batch.Documents[1].Id, new DateOnly(2026, 1, 5), 40.05m, "debit", "Shopping", "COFFEE SHOP"),
                Movement(_batch.Documents[1].Id, new DateOnly(2026, 2, 3), 15m, "debit", "Travel", "Taxi"),
                Movement(_batch.Documents[0].Id, new DateOnly(2026, 1, 9), 500m, "debit", "Meals", "Duplicate")
            );
            await seed.SaveChangesAsync();
        }
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var reader = new CustomerInsightsReader(db);
        var byText = new MovementSort(MovementSortField.Description, false);
        var everything = new CustomerMovementFilter();
        var flaggedOnly = new CustomerMovementFilter(PossibleDuplicate: true);

        var page = await reader.ListMovementsAsync(_tenant, _customer, everything, byText, 1, 50);
        var filtered = await reader.ListMovementsAsync(_tenant, _customer, flaggedOnly, byText, 1, 50);
        var export = await reader.ListForExportAsync(_tenant, _customer, everything, byText, 100);

        // "Taxi" se repite dentro del mismo estado y "Duplicate" solo tiene una copia excluida: no se marcan.
        string[] expected = ["Coffee Shop", "COFFEE SHOP"];
        Assert.Equal(expected, page.Items.Where(m => m.PossibleDuplicate).Select(m => m.Description).Order());
        Assert.Equal(expected, filtered.Items.Select(m => m.Description).Order());
        Assert.Equal(expected, export.Where(m => m.PossibleDuplicate).Select(m => m.Description).Order());
        Assert.Equal(2, await reader.CountPossibleDuplicatesAsync(_tenant, _customer, everything));
        Assert.Equal(
            7,
            (
                await reader.ListMovementsAsync(
                    _tenant,
                    _customer,
                    new CustomerMovementFilter(PossibleDuplicate: false),
                    byText,
                    1,
                    50
                )
            ).TotalCount
        );
    }

    [Fact]
    public async Task The_export_reads_the_filtered_rows_in_order_and_stops_at_the_limit()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var reader = new CustomerInsightsReader(db);
        var meals = new CustomerMovementFilter(Category: "Meals");
        var byAmount = new MovementSort(MovementSortField.Amount, true);

        var all = await reader.ListForExportAsync(_tenant, _customer, meals, byAmount, 100);
        var capped = await reader.ListForExportAsync(_tenant, _customer, meals, byAmount, 2);

        Assert.Equal(["Duplicate", "Restaurant", "Coffee Shop"], all.Select(m => m.Description).ToArray());
        Assert.Equal(MovementReviewStatus.Excluded, all[0].ReviewStatus);
        Assert.Equal(["Duplicate", "Restaurant"], capped.Select(m => m.Description).ToArray());
        Assert.Empty(await reader.ListForExportAsync(Guid.NewGuid(), _customer, meals, byAmount, 100));
    }

    private FinancialMovement Movement(
        Guid document,
        DateOnly date,
        decimal amount,
        string direction,
        string category,
        string description,
        string currency = "USD"
    ) =>
        FinancialMovement
            .Create(_tenant, _customer, document, date, description, amount, currency, direction, category, 1)
            .Value;
}

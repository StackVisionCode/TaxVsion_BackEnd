using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.Csv;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Application.Imports.Queries;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Application;

public sealed class CustomerMovementsExportTests
{
    private static readonly CustomerMovementFilter Everything = new();
    private static readonly DateTime Now = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private readonly Guid _user = Guid.NewGuid();

    [Fact]
    public async Task Export_lists_every_movement_of_the_client_with_the_agreed_columns()
    {
        await using var h = await Seeded();
        var january = await Batch(h);
        var february = await Batch(h);
        await Movement(h, january, new DateOnly(2026, 1, 5), 1000m, "credit", "Income", "Payroll");
        var duplicate = await Movement(h, january, new DateOnly(2026, 1, 9), 40.1m, "debit", "Meals", "Coffee shop");
        var edited = await Movement(h, february, new DateOnly(2026, 2, 3), 59.905m, "debit", "Meals", "Restorant");
        await Movement(h, february, new DateOnly(2026, 2, 4), 20m, "debit", "Travel", "Taxi", currency: "EUR");
        duplicate.Review(MovementReviewStatus.Excluded, "Duplicate", _user, Now);
        edited.Correct(new MovementCorrection(Description: "Restaurant"), edited.Version, _user, Now);
        await h.Db.SaveChangesAsync();

        var export = (await Export(h, Everything)).Value;

        Assert.Equal(
            [
                "Date",
                "Description",
                "Direction",
                "Amount",
                "Currency",
                "Category",
                "Review status",
                "Source page",
                "Edited",
                "Possible duplicate",
            ],
            export.Headers
        );
        Assert.Equal(
            [
                "2026-02-04|Taxi|Expense|20.00|EUR|Travel|Needs review|1|No|No",
                "2026-02-03|Restaurant|Expense|59.905|USD|Meals|Reviewed|1|Yes|No",
                "2026-01-09|Coffee shop|Expense|40.10|USD|Meals|Excluded|1|No|No",
                "2026-01-05|Payroll|Income|1000.00|USD|Income|Needs review|1|No|No",
            ],
            Lines(export)
        );
    }

    [Fact]
    public async Task Export_tells_which_movements_may_be_in_two_statements()
    {
        await using var h = await Seeded();
        var january = await Batch(h);
        var resent = await Batch(h);
        await Movement(h, january, new DateOnly(2026, 1, 5), 40m, "debit", "Meals", "Coffee shop");
        await Movement(h, january, new DateOnly(2026, 1, 6), 15m, "debit", "Travel", "Taxi");
        await Movement(h, resent, new DateOnly(2026, 1, 5), 40m, "debit", "Meals", "Coffee shop");

        var export = (await Export(h, Everything, "date")).Value;
        var flagged = (await Export(h, new CustomerMovementFilter(PossibleDuplicate: true))).Value;

        Assert.Equal(["Yes", "Yes", "No"], Column(export, 9));
        Assert.Equal(2, flagged.Rows.Count);
    }

    [Fact]
    public async Task Export_uses_the_same_filters_and_order_as_the_table()
    {
        await using var h = await Seeded();
        var document = await Batch(h);
        await Movement(h, document, new DateOnly(2026, 1, 5), 30m, "debit", "Meals", "Coffee");
        await Movement(h, document, new DateOnly(2026, 1, 9), 10m, "debit", "Meals", "Bagel");
        await Movement(h, document, new DateOnly(2026, 2, 3), 20m, "debit", "Travel", "Taxi");
        await Movement(h, document, new DateOnly(2026, 2, 4), 99m, "credit", "Income", "Refund");
        var filter = new CustomerMovementFilter(
            From: new DateOnly(2026, 1, 1),
            To: new DateOnly(2026, 2, 3),
            Direction: "debit"
        );

        var export = (await Export(h, filter, sort: "amount")).Value;
        var table = (
            await ListCustomerMovementsHandler.Handle(
                new ListCustomerMovementsQuery(_tenant, _user, _customer, true, filter, "amount", 1, 100),
                h.Insights,
                h.Access,
                h.Visibility,
                CancellationToken.None
            )
        ).Value;

        Assert.Equal(["Bagel", "Taxi", "Coffee"], Column(export, 1));
        Assert.Equal(table.Items.Select(m => m.Description).ToArray(), Column(export, 1));
        Assert.Equal(["Meals"], Column((await Export(h, new CustomerMovementFilter(Search: "bag"))).Value, 5));
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://x\")")]
    [InlineData("+1+1")]
    [InlineData("-2+3")]
    [InlineData("@SUM(A1)")]
    public async Task Text_that_a_spreadsheet_would_run_as_a_formula_is_written_as_plain_text(string text)
    {
        await using var h = await Seeded();
        var document = await Batch(h);
        await Movement(h, document, new DateOnly(2026, 1, 5), 30m, "debit", "Meals", text);

        var row = Assert.Single((await Export(h, Everything)).Value.Rows);

        Assert.Equal("'" + text, row[1]);
    }

    [Fact]
    public async Task The_file_is_valid_csv_even_with_commas_quotes_and_line_breaks()
    {
        await using var h = await Seeded();
        var document = await Batch(h);
        await Movement(
            h,
            document,
            new DateOnly(2026, 1, 5),
            1234.5m,
            "debit",
            "Software & Subscriptions",
            "Joe's \"Diner\"\nNY"
        );

        var export = (await Export(h, Everything)).Value;
        var csv = CsvWriter.Write(export.Headers, export.Rows);

        Assert.Equal(
            "Date,Description,Direction,Amount,Currency,Category,Review status,Source page,Edited,Possible duplicate\r\n"
                + "2026-01-05,\"Joe's \"\"Diner\"\"\nNY\",Expense,1234.50,USD,Software & Subscriptions,Needs review,1,No,No\r\n",
            csv
        );
    }

    [Fact]
    public async Task The_file_name_tells_the_dates_and_never_the_client()
    {
        await using var h = await Seeded();
        var from = new DateOnly(2026, 1, 1);
        var to = new DateOnly(2026, 1, 31);

        Assert.Equal("financial-transactions.csv", (await Export(h, Everything)).Value.FileName);
        Assert.Equal(
            "financial-transactions-from-2026-01-01-to-2026-01-31.csv",
            (await Export(h, new CustomerMovementFilter(From: from, To: to))).Value.FileName
        );
        Assert.Equal(
            "financial-transactions-to-2026-01-31.csv",
            (await Export(h, new CustomerMovementFilter(To: to))).Value.FileName
        );
    }

    [Fact]
    public async Task Only_staff_who_can_see_the_client_export_its_movements()
    {
        await using var h = await Seeded();
        var document = await Batch(h);
        await Movement(h, document, new DateOnly(2026, 1, 5), 30m, "debit", "Meals", "Coffee");

        Assert.Equal("Import.CustomerNotFound", (await Export(h, Everything, canViewAll: false)).Error.Code);
        await h.AssignAsync(_customer, _user);
        Assert.Single((await Export(h, Everything, canViewAll: false)).Value.Rows);
        Assert.Equal("Import.CustomerNotFound", (await Export(h, Everything, tenant: Guid.NewGuid())).Error.Code);
    }

    [Fact]
    public async Task A_filter_or_order_that_makes_no_sense_is_rejected()
    {
        await using var h = await Seeded();
        var inverted = new CustomerMovementFilter(From: new DateOnly(2026, 2, 1), To: new DateOnly(2026, 1, 1));

        Assert.Equal("Import.Movement.InvalidFilter", (await Export(h, inverted)).Error.Code);
        Assert.Equal("Import.Movement.InvalidFilter", (await Export(h, Everything, sort: "color")).Error.Code);
    }

    [Fact]
    public async Task An_export_over_the_limit_asks_to_narrow_the_search_instead_of_cutting_rows()
    {
        await using var h = await Seeded();
        var reader = new EndlessReader();

        var result = await ExportCustomerMovementsHandler.Handle(
            new ExportCustomerMovementsQuery(_tenant, _user, _customer, true, Everything, null),
            reader,
            h.Access,
            h.Visibility,
            h.Exports,
            h.Db,
            CancellationToken.None
        );

        Assert.Equal("Import.Movement.ExportTooLarge", result.Error.Code);
        Assert.Empty(h.Db.MovementExportRecords);
        // Pide una fila de más para saber que hay más, nunca la base entera.
        Assert.Equal(ExportCustomerMovementsHandler.MaxRows + 1, reader.Asked);
    }

    // F3-02 (SP-35): bajar el CSV deja quién, qué cliente, cuántas filas y el rango; nunca el contenido.
    [Fact]
    public async Task Export_leaves_a_record_of_who_downloaded_it()
    {
        await using var h = await Seeded();
        var batch = await Batch(h);
        await Movement(h, batch, new DateOnly(2026, 1, 5), 1000m, "credit", "Income", "Payroll");
        await Movement(h, batch, new DateOnly(2026, 1, 9), 40m, "debit", "Meals", "Coffee shop");

        var result = await Export(h, new CustomerMovementFilter(From: new DateOnly(2026, 1, 1)));

        Assert.True(result.IsSuccess);
        var record = Assert.Single(h.Db.MovementExportRecords);
        Assert.Equal(_tenant, record.TenantId);
        Assert.Equal(_customer, record.CustomerId);
        Assert.Equal(_user, record.ExportedBy);
        Assert.Equal(2, record.RowCount);
        Assert.Equal(new DateOnly(2026, 1, 1), record.FromDate);
        Assert.Null(record.ToDate);
    }

    private static string[] Column(CustomerMovementsExport export, int index) =>
        export.Rows.Select(r => r[index] ?? "").ToArray();

    private static string[] Lines(CustomerMovementsExport export) =>
        export.Rows.Select(r => string.Join('|', r)).ToArray();

    private async Task<FinancialTestHarness> Seeded()
    {
        var h = new FinancialTestHarness(_tenant);
        await h.SeedTenantAsync();
        await h.SeedCustomerAsync(_customer, name: "Assigned client");
        return h;
    }

    private async Task<ImportBatch> Batch(FinancialTestHarness h)
    {
        var batch = ImportBatch.Create(_tenant, _customer, _user, [Guid.NewGuid()]).Value;
        batch.MarkDocumentReady(batch.Documents[0].Id);
        Assert.True(await h.Batches.TryAddAsync(batch, CancellationToken.None));
        return batch;
    }

    private async Task<FinancialMovement> Movement(
        FinancialTestHarness h,
        ImportBatch batch,
        DateOnly date,
        decimal amount,
        string direction,
        string category,
        string description,
        string currency = "USD"
    )
    {
        var movement = FinancialMovement
            .Create(
                _tenant,
                _customer,
                batch.Documents[0].Id,
                date,
                description,
                amount,
                currency,
                direction,
                category,
                1
            )
            .Value;
        h.Movements.Add(movement);
        await h.Db.SaveChangesAsync();
        return movement;
    }

    private Task<Result<CustomerMovementsExport>> Export(
        FinancialTestHarness h,
        CustomerMovementFilter filter,
        string? sort = null,
        bool canViewAll = true,
        Guid? tenant = null
    ) =>
        ExportCustomerMovementsHandler.Handle(
            new ExportCustomerMovementsQuery(tenant ?? _tenant, _user, _customer, canViewAll, filter, sort),
            h.Insights,
            h.Access,
            h.Visibility,
            h.Exports,
            h.Db,
            CancellationToken.None
        );

    // Devuelve tantas filas como se le pidan: sirve para probar el tope sin sembrar miles de movimientos.
    private sealed class EndlessReader : ICustomerInsightsReader
    {
        public int Asked { get; private set; }

        public Task<IReadOnlyList<FinancialMovementView>> ListForExportAsync(
            Guid tenantId,
            Guid customerId,
            CustomerMovementFilter filter,
            MovementSort sort,
            int take,
            CancellationToken ct = default
        )
        {
            Asked = take;
            var row = new FinancialMovementView(
                Guid.NewGuid(),
                Guid.NewGuid(),
                new DateOnly(2026, 1, 5),
                "Coffee",
                1m,
                "USD",
                FinancialMovement.Debit,
                "Meals",
                1,
                true,
                MovementReviewStatus.NeedsReview,
                1,
                null,
                null
            );
            return Task.FromResult<IReadOnlyList<FinancialMovementView>>(Enumerable.Repeat(row, take).ToArray());
        }

        public Task<IReadOnlyList<MovementDayTotal>> TotalsByDayAsync(
            Guid tenantId,
            Guid customerId,
            CustomerMovementFilter filter,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<MovementCategoryTotal>> TotalsByCategoryAsync(
            Guid tenantId,
            Guid customerId,
            CustomerMovementFilter filter,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<MovementStatusCount>> CountByStatusAsync(
            Guid tenantId,
            Guid customerId,
            CustomerMovementFilter filter,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<int> CountPossibleDuplicatesAsync(
            Guid tenantId,
            Guid customerId,
            CustomerMovementFilter filter,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<FinancialMovementView>> ListLargestAsync(
            Guid tenantId,
            Guid customerId,
            CustomerMovementFilter filter,
            string currency,
            int take,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<MovementPeriodView>> ListPeriodsAsync(
            Guid tenantId,
            Guid customerId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<CustomerStatementView>> ListStatementsAsync(
            Guid tenantId,
            Guid customerId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<PagedResult<FinancialMovementView>> ListMovementsAsync(
            Guid tenantId,
            Guid customerId,
            CustomerMovementFilter filter,
            MovementSort sort,
            int page,
            int pageSize,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }
}

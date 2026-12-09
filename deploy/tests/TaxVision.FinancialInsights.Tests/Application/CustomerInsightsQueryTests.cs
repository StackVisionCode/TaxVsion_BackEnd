using BuildingBlocks.Common;
using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Application.Imports.Queries;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Application;

public sealed class CustomerInsightsQueryTests
{
    private static readonly CustomerMovementFilter Everything = new();
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly Guid _user = Guid.NewGuid();

    [Fact]
    public async Task Summary_joins_every_import_of_the_client_and_adds_per_currency()
    {
        await using var h = await Seeded();
        var january = await Batch(h, _customer);
        var february = await Batch(h, _customer);
        var foreign = await Batch(h, _other);
        await Movement(h, january, new DateOnly(2026, 1, 5), 1000m, "credit", "Income", "Payroll");
        await Movement(h, january, new DateOnly(2026, 1, 9), 40.10m, "debit", "Meals", "Coffee shop");
        await Movement(h, february, new DateOnly(2026, 2, 3), 59.90m, "debit", "Meals", "Restaurant");
        await Movement(h, february, new DateOnly(2026, 2, 3), 20m, "debit", "Travel", "Taxi", currency: "EUR");
        await Movement(h, foreign, new DateOnly(2026, 1, 5), 999m, "credit", "Income", "Not mine", customer: _other);

        var summary = (await Summary(h, Everything)).Value;

        Assert.Equal(_customer, summary.CustomerId);
        Assert.Equal("Assigned client", summary.CustomerDisplayName);
        Assert.Equal(["EUR", "USD"], summary.Currencies.Select(c => c.Currency).ToArray());
        var usd = summary.Currencies.Single(c => c.Currency == "USD");
        Assert.Equal(1000m, usd.Income);
        Assert.Equal(100m, usd.Expenses);
        Assert.Equal(900m, usd.Net);
        Assert.Equal(3, usd.MovementCount);
        Assert.Equal((1, 2), (usd.IncomeCount, usd.ExpenseCount));
        Assert.Equal(20m, summary.Currencies.Single(c => c.Currency == "EUR").Expenses);
    }

    [Fact]
    public async Task Summary_groups_by_category_and_by_day()
    {
        await using var h = await Seeded();
        var document = await Batch(h, _customer);
        await Movement(h, document, new DateOnly(2026, 1, 5), 1000m, "credit", "Income", "Payroll");
        await Movement(h, document, new DateOnly(2026, 1, 5), 40m, "debit", "Meals", "Coffee shop");
        await Movement(h, document, new DateOnly(2026, 1, 9), 60m, "debit", "Meals", "Restaurant");
        await Movement(h, document, new DateOnly(2026, 1, 9), 15m, "debit", "Travel", "Taxi");

        var usd = Assert.Single((await Summary(h, Everything)).Value.Currencies);

        Assert.Equal(
            [
                new CategoryTotalView("Income", 1000m, 0m, 1),
                new CategoryTotalView("Meals", 0m, 100m, 2),
                new CategoryTotalView("Travel", 0m, 15m, 1),
            ],
            usd.Categories
        );
        Assert.Equal(
            [
                new DailyTotalView(new DateOnly(2026, 1, 5), 1000m, 40m),
                new DailyTotalView(new DateOnly(2026, 1, 9), 0m, 75m),
            ],
            usd.Days
        );
    }

    [Fact]
    public async Task Excluded_movements_stay_visible_but_never_add_up()
    {
        await using var h = await Seeded();
        var document = await Batch(h, _customer);
        await Movement(h, document, new DateOnly(2026, 1, 5), 100m, "debit", "Meals", "Kept");
        var duplicate = await Movement(h, document, new DateOnly(2026, 1, 5), 100m, "debit", "Meals", "Duplicate");
        var reviewed = await Movement(h, document, new DateOnly(2026, 1, 6), 30m, "debit", "Travel", "Taxi");
        duplicate.Review(MovementReviewStatus.Excluded, "Duplicate", _user, DateTime.UtcNow);
        reviewed.Review(MovementReviewStatus.Reviewed, null, _user, DateTime.UtcNow);
        await h.Db.SaveChangesAsync();

        var summary = (await Summary(h, Everything)).Value;
        var page = (await Movements(h, Everything)).Value;

        var usd = Assert.Single(summary.Currencies);
        Assert.Equal(130m, usd.Expenses);
        Assert.Equal(2, usd.MovementCount);
        Assert.DoesNotContain(usd.LargestMovements, m => m.Id == duplicate.Id);
        Assert.Equal(new ReviewProgressView(3, 1, 1, 1), summary.Review);
        Assert.Equal(3, page.TotalCount);
        Assert.Contains(page.Items, m => m.Id == duplicate.Id && m.ReviewStatus == MovementReviewStatus.Excluded);
    }

    [Fact]
    public async Task Summary_follows_the_period_the_import_and_the_statement_chosen()
    {
        await using var h = await Seeded();
        var january = await Batch(h, _customer);
        var february = await Batch(h, _customer, files: 2);
        await Movement(h, january, new DateOnly(2026, 1, 5), 10m, "debit", "Meals", "January");
        await Movement(h, february, new DateOnly(2026, 2, 3), 20m, "debit", "Meals", "February A");
        await Movement(h, february, new DateOnly(2026, 2, 20), 40m, "debit", "Meals", "February B", documentIndex: 1);

        async Task<decimal> Expenses(CustomerMovementFilter filter) =>
            (await Summary(h, filter)).Value.Currencies.Sum(c => c.Expenses);

        Assert.Equal(70m, await Expenses(Everything));
        Assert.Equal(
            60m,
            await Expenses(new CustomerMovementFilter(From: new DateOnly(2026, 2, 1), To: new DateOnly(2026, 2, 28)))
        );
        Assert.Equal(10m, await Expenses(new CustomerMovementFilter(To: new DateOnly(2026, 1, 31))));
        Assert.Equal(60m, await Expenses(new CustomerMovementFilter(BatchId: february.Id)));
        Assert.Equal(40m, await Expenses(new CustomerMovementFilter(DocumentId: february.Documents[1].Id)));
    }

    [Fact]
    public async Task Statements_and_periods_list_everything_the_client_has_whatever_the_filter()
    {
        await using var h = await Seeded();
        var january = await Batch(h, _customer);
        var failed = await Batch(h, _customer);
        failed.StartProcessing(failed.Documents[0].Id);
        failed.FailDocument(failed.Documents[0].Id, "StorageDownload");
        await h.Db.SaveChangesAsync();
        await Movement(h, january, new DateOnly(2026, 1, 5), 10m, "debit", "Meals", "A");
        await Movement(h, january, new DateOnly(2026, 3, 9), 20m, "debit", "Meals", "B");
        await Movement(h, january, new DateOnly(2026, 3, 30), 20m, "debit", "Meals", "C", page: 3);

        var summary = (await Summary(h, new CustomerMovementFilter(From: new DateOnly(2030, 1, 1)))).Value;

        Assert.Empty(summary.Currencies);
        Assert.Equal([new MovementPeriodView(2026, 1, 1), new MovementPeriodView(2026, 3, 2)], summary.Periods);
        Assert.Equal(2, summary.Statements.Count);
        var read = summary.Statements.Single(s => s.DocumentId == january.Documents[0].Id);
        Assert.Equal(january.Id, read.BatchId);
        Assert.Equal(january.Documents[0].FileId, read.FileId);
        Assert.Equal(3, read.MovementCount);
        Assert.Equal(new DateOnly(2026, 1, 5), read.FirstTransactionDate);
        Assert.Equal(new DateOnly(2026, 3, 30), read.LastTransactionDate);
        Assert.Equal(3, read.PagesRead);
        var broken = summary.Statements.Single(s => s.DocumentId == failed.Documents[0].Id);
        Assert.Equal(ImportDocumentStatus.Failed, broken.Status);
        Assert.Equal("StorageDownload", broken.FailureReason);
        Assert.Equal(0, broken.MovementCount);
        Assert.Null(broken.FirstTransactionDate);
        Assert.Equal(0, broken.PagesRead);
    }

    [Fact]
    public async Task Largest_movements_are_the_top_four_of_each_currency()
    {
        await using var h = await Seeded();
        var document = await Batch(h, _customer);
        foreach (var amount in new[] { 5m, 900m, 20m, 300m, 70m, 45m })
            await Movement(h, document, new DateOnly(2026, 1, 5), amount, "debit", "Meals", $"Row {amount}");

        var usd = Assert.Single((await Summary(h, Everything)).Value.Currencies);

        Assert.Equal([900m, 300m, 70m, 45m], usd.LargestMovements.Select(m => m.Amount).ToArray());
    }

    [Fact]
    public async Task Movements_are_paged_and_sorted_by_the_server()
    {
        await using var h = await Seeded();
        var document = await Batch(h, _customer);
        await Movement(h, document, new DateOnly(2026, 1, 5), 30m, "debit", "Meals", "Bravo");
        await Movement(h, document, new DateOnly(2026, 1, 7), 10m, "debit", "Travel", "Alpha");
        await Movement(h, document, new DateOnly(2026, 1, 6), 20m, "credit", "Income", "Charlie");

        var newestFirst = (await Movements(h, Everything)).Value;
        var secondPage = (await Movements(h, Everything, page: 2, pageSize: 2)).Value;
        var byAmount = (await Movements(h, Everything, sort: "amount")).Value;
        var byText = (await Movements(h, Everything, sort: "description")).Value;
        var byTextDescending = (await Movements(h, Everything, sort: "-description")).Value;

        Assert.Equal(["Alpha", "Charlie", "Bravo"], newestFirst.Items.Select(m => m.Description).ToArray());
        Assert.Equal(3, secondPage.TotalCount);
        Assert.Equal("Bravo", Assert.Single(secondPage.Items).Description);
        Assert.Equal([10m, 20m, 30m], byAmount.Items.Select(m => m.Amount).ToArray());
        Assert.Equal(["Alpha", "Bravo", "Charlie"], byText.Items.Select(m => m.Description).ToArray());
        Assert.Equal(["Charlie", "Bravo", "Alpha"], byTextDescending.Items.Select(m => m.Description).ToArray());
        Assert.Equal(20, newestFirst.Size);
        Assert.Equal(20, (await Movements(h, Everything, pageSize: 5000)).Value.Size);
    }

    [Fact]
    public async Task Movements_filter_by_category_direction_status_currency_and_text()
    {
        await using var h = await Seeded();
        var document = await Batch(h, _customer);
        await Movement(h, document, new DateOnly(2026, 1, 5), 30m, "debit", "Meals", "Coffee Shop");
        var taxi = await Movement(h, document, new DateOnly(2026, 1, 7), 10m, "debit", "Travel", "Taxi");
        await Movement(h, document, new DateOnly(2026, 1, 6), 20m, "credit", "Income", "Payroll");
        await Movement(h, document, new DateOnly(2026, 1, 6), 20m, "debit", "Meals", "Tapas", currency: "EUR");
        taxi.Review(MovementReviewStatus.Reviewed, null, _user, DateTime.UtcNow);
        await h.Db.SaveChangesAsync();

        async Task<string[]> Found(CustomerMovementFilter filter) =>
            (await Movements(h, filter, sort: "description")).Value.Items.Select(m => m.Description).ToArray();

        Assert.Equal(["Coffee Shop", "Tapas"], await Found(new CustomerMovementFilter(Category: "Meals")));
        Assert.Equal(["Payroll"], await Found(new CustomerMovementFilter(Direction: "credit")));
        Assert.Equal(["Taxi"], await Found(new CustomerMovementFilter(Status: MovementReviewStatus.Reviewed)));
        Assert.Equal(["Tapas"], await Found(new CustomerMovementFilter(Currency: "eur")));
        Assert.Equal(["Coffee Shop"], await Found(new CustomerMovementFilter(Search: "  coffee ")));
        Assert.Equal(["Taxi"], await Found(new CustomerMovementFilter(Search: "trav")));
        // También por importe, como se lee en la tabla.
        Assert.Equal(["Coffee Shop"], await Found(new CustomerMovementFilter(Search: "30")));
    }

    [Fact]
    public async Task Statements_show_their_bank_and_period_and_movements_filter_by_account()
    {
        await using var h = await Seeded();
        var batch = await Batch(h, _customer, files: 3);
        await Movement(h, batch, new DateOnly(2026, 1, 5), 10m, "debit", "Meals", "Checking coffee");
        await Movement(h, batch, new DateOnly(2026, 1, 6), 20m, "debit", "Meals", "Savings fee", documentIndex: 1);
        await Movement(h, batch, new DateOnly(2026, 1, 7), 30m, "debit", "Meals", "Old statement", documentIndex: 2);
        var january = (new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31));
        await Analyzed(
            h,
            batch,
            0,
            StatementDetails.Create("Chase", "000111116789", "checking", january.Item1, january.Item2)
        );
        await Analyzed(h, batch, 1, StatementDetails.Create("Chase", "000222224321", "savings", null, null));
        await Analyzed(h, batch, 2, null);

        var statements = (await Summary(h, Everything)).Value.Statements;
        async Task<string[]> Found(string account) =>
            (await Movements(h, new CustomerMovementFilter(Account: account)))
                .Value.Items.Select(m => m.Description)
                .ToArray();

        var checking = statements.Single(s => s.DocumentId == batch.Documents[0].Id);
        Assert.Equal("Chase", checking.InstitutionName);
        Assert.Equal("6789", checking.AccountLast4);
        Assert.Equal("checking", checking.AccountType);
        Assert.Equal(january.Item1, checking.StatementStart);
        Assert.Equal(january.Item2, checking.StatementEnd);
        Assert.Null(statements.Single(s => s.DocumentId == batch.Documents[2].Id).AccountLast4);
        Assert.Equal(["Checking coffee"], await Found("6789"));
        Assert.Equal(["Savings fee"], await Found(" 4321 "));
        Assert.Equal(["Old statement"], await Found("Unidentified"));
        Assert.Empty(await Found("0000"));
        Assert.Equal(20m, (await Summary(h, new CustomerMovementFilter(Account: "4321"))).Value.Currencies[0].Expenses);
        foreach (var invalid in new[] { "678", "67890", "abcd", "000111116789" })
            Assert.Equal(
                "Import.Movement.InvalidFilter",
                (await Movements(h, new CustomerMovementFilter(Account: invalid))).Error.Code
            );
    }

    [Fact]
    public async Task The_same_movement_in_two_statements_is_flagged_as_a_possible_duplicate()
    {
        await using var h = await Seeded();
        var batch = await Batch(h, _customer, files: 2);
        var day = new DateOnly(2026, 1, 5);
        var first = await Movement(h, batch, day, 45.10m, "debit", "Meals", "Coffee Shop #12");
        var twin = await Movement(h, batch, day, 45.10m, "debit", "Shopping", "COFFEE SHOP #12", documentIndex: 1);
        // Dos cargos iguales dentro del mismo estado son reales: no se marcan.
        await Movement(h, batch, day, 3m, "debit", "Bank Fees", "ATM fee");
        await Movement(h, batch, day, 3m, "debit", "Bank Fees", "ATM fee");
        // Con un dato distinto ya no es el mismo movimiento.
        await Movement(h, batch, day, 45.10m, "credit", "Refund", "Coffee Shop #12", documentIndex: 1);
        await Movement(h, batch, day, 45.10m, "debit", "Meals", "Coffee Shop #12", "EUR", documentIndex: 1);
        await Movement(h, batch, day.AddDays(1), 45.10m, "debit", "Meals", "Coffee Shop #12", documentIndex: 1);
        // Lo de otro cliente nunca cuenta.
        var foreign = await Batch(h, _other);
        await Movement(h, foreign, day, 3m, "debit", "Bank Fees", "ATM fee", customer: _other);

        async Task<Guid[]> Flagged(CustomerMovementFilter filter) =>
            (await Movements(h, filter)).Value.Items.Where(m => m.PossibleDuplicate).Select(m => m.Id).ToArray();
        var pair = new[] { first.Id, twin.Id }.Order().ToArray();

        Assert.Equal(pair, (await Flagged(Everything)).Order().ToArray());
        Assert.Equal(2, (await Summary(h, Everything)).Value.Review.PossibleDuplicates);
        var only = (await Movements(h, new CustomerMovementFilter(PossibleDuplicate: true))).Value;
        Assert.Equal(pair, only.Items.Select(m => m.Id).Order().ToArray());
        Assert.Equal(5, (await Movements(h, new CustomerMovementFilter(PossibleDuplicate: false))).Value.TotalCount);
        // La marca mira todo lo del cliente, aunque el filtro deje fuera a la copia.
        Assert.Equal([first.Id], await Flagged(new CustomerMovementFilter(DocumentId: batch.Documents[0].Id)));

        // Al excluir la copia deja de sumar dos veces: la marca se quita de las dos.
        twin.Review(MovementReviewStatus.Excluded, "Duplicate", _user, DateTime.UtcNow);
        await h.Db.SaveChangesAsync();

        Assert.Empty(await Flagged(Everything));
        Assert.Equal(0, (await Summary(h, Everything)).Value.Review.PossibleDuplicates);
    }

    [Fact]
    public async Task A_statement_left_for_review_tells_why()
    {
        await using var h = await Seeded();
        var batch = await Batch(h, _customer, files: 2);
        var january = StatementDetails.Create("Chase", "6789", "checking", new(2026, 1, 1), new(2026, 1, 31));
        await Analyzed(h, batch, 0, january);
        Assert.True(batch.StartProcessing(batch.Documents[1].Id).IsSuccess);
        Assert.True(
            batch
                .CompleteDocument(batch.Documents[1].Id, false, january, ImportDocument.OverlappingPeriodReason)
                .IsSuccess
        );
        await h.Db.SaveChangesAsync();

        var statements = (await Summary(h, Everything)).Value.Statements;

        Assert.Null(statements.Single(s => s.DocumentId == batch.Documents[0].Id).ReviewReason);
        var overlapping = statements.Single(s => s.DocumentId == batch.Documents[1].Id);
        Assert.Equal(ImportDocumentStatus.NeedsReview, overlapping.Status);
        Assert.Equal("OverlappingPeriod", overlapping.ReviewReason);
    }

    [Fact]
    public async Task A_statement_tells_what_was_left_unread_and_whether_it_can_be_tried_again()
    {
        await using var h = await Seeded();
        var batch = await Batch(h, _customer, files: 4);
        var ids = batch.Documents.Select(d => d.Id).ToArray();
        foreach (var id in ids)
            Assert.True(batch.StartProcessing(id).IsSuccess);
        batch.CompleteDocument(ids[0], false, gaps: new DocumentReadGaps(3, 2));
        batch.HoldDocumentForReview(ids[1], "TenantAiLimit");
        batch.FailDocument(ids[2], "Interrupted");
        batch.FailDocument(ids[3], "ProcessingError");
        // El último ya llamó al modelo: reintentarlo sería cobrar dos veces.
        h.Db.AiProcessingReservations.Add(AiProcessingReservation.Create(_tenant, ids[3], "m", DateTime.UtcNow).Value);
        await h.Db.SaveChangesAsync();

        var statements = (await Summary(h, Everything)).Value.Statements.ToDictionary(s => s.DocumentId);

        Assert.Equal((3, 2, false), Gaps(statements[ids[0]]));
        Assert.Equal((0, 0, true), Gaps(statements[ids[1]]));
        Assert.Equal((0, 0, true), Gaps(statements[ids[2]]));
        Assert.Equal((0, 0, false), Gaps(statements[ids[3]]));

        static (int, int, bool) Gaps(CustomerStatementView s) => (s.UnreadPages, s.DiscardedSuggestions, s.CanRetry);
    }

    [Fact]
    public async Task Text_saved_before_the_catalog_is_read_as_its_category_without_being_rewritten()
    {
        await using var h = await Seeded();
        var document = await Batch(h, _customer);
        await Movement(h, document, new DateOnly(2026, 1, 5), 100m, "debit", "Transfer", "To savings");
        var plural = await Movement(h, document, new DateOnly(2026, 1, 6), 50m, "debit", "Transfer", "Wire");
        var bank = await Movement(h, document, new DateOnly(2026, 1, 7), 25m, "debit", "Transfer", "Zelle");
        var unknown = await Movement(h, document, new DateOnly(2026, 1, 8), 10m, "debit", "Meals", "Mystery");
        await Movement(h, document, new DateOnly(2026, 1, 9), 5m, "debit", "Meals", "Coffee");
        await Legacy(h, plural, "Transfers");
        await Legacy(h, bank, "bank transfer");
        await Legacy(h, unknown, "Something the model made up");

        var usd = Assert.Single((await Summary(h, Everything)).Value.Currencies);
        async Task<string[]> Found(string category) =>
            (await Movements(h, new CustomerMovementFilter(Category: category), sort: "date"))
                .Value.Items.Select(m => m.Description)
                .ToArray();

        Assert.Equal(
            [
                new CategoryTotalView("Meals", 0m, 5m, 1),
                new CategoryTotalView("Transfer", 0m, 175m, 3),
                new CategoryTotalView("Uncategorized", 0m, 10m, 1),
            ],
            usd.Categories
        );
        Assert.Equal(["To savings", "Wire", "Zelle"], await Found("transfer"));
        Assert.Equal(["Mystery"], await Found("Uncategorized"));
        Assert.Equal(["Coffee"], await Found("Meals"));
        var page = (await Movements(h, Everything, sort: "date")).Value;
        Assert.Equal(
            ["Transfer", "Transfer", "Transfer", "Uncategorized", "Meals"],
            page.Items.Select(m => m.SuggestedCategory).ToArray()
        );
        // Lo guardado no se toca.
        Assert.Equal(
            "Transfers",
            (await h.Db.FinancialMovements.SingleAsync(m => m.Id == plural.Id)).SuggestedCategory
        );
        // Un nombre fuera del catálogo se busca como categoría propia de la oficina: aquí no hay ninguna.
        Assert.Empty((await Movements(h, new CustomerMovementFilter(Category: "Pets"))).Value.Items);
        Assert.Equal(
            "Import.Movement.InvalidFilter",
            (await Movements(h, new CustomerMovementFilter(Category: "#Pets"))).Error.Code
        );
    }

    [Fact]
    public async Task Only_staff_who_can_see_the_client_read_its_insights()
    {
        await using var h = await Seeded();
        var inactive = Guid.NewGuid();
        await h.SeedCustomerAsync(inactive, active: false, name: "Former client");
        var document = await Batch(h, _customer);
        await Movement(h, document, new DateOnly(2026, 1, 5), 30m, "debit", "Meals", "Coffee");

        Assert.Equal("Import.CustomerNotFound", (await Summary(h, Everything, canViewAll: false)).Error.Code);
        Assert.Equal("Import.CustomerNotFound", (await Movements(h, Everything, canViewAll: false)).Error.Code);
        await h.AssignAsync(_customer, _user);
        Assert.True((await Summary(h, Everything, canViewAll: false)).IsSuccess);
        Assert.True((await Movements(h, Everything, canViewAll: false)).IsSuccess);
        // Lectura: también el historial de un cliente desactivado.
        Assert.True((await Summary(h, Everything, customer: inactive)).IsSuccess);
        Assert.Equal("Import.CustomerNotFound", (await Summary(h, Everything, customer: Guid.NewGuid())).Error.Code);

        var fromAnotherOffice = await GetCustomerInsightsSummaryHandler.Handle(
            new GetCustomerInsightsSummaryQuery(Guid.NewGuid(), _user, _customer, true, Everything),
            h.Insights,
            h.Access,
            h.Visibility,
            CancellationToken.None
        );
        Assert.Equal("Import.CustomerNotFound", fromAnotherOffice.Error.Code);
    }

    [Fact]
    public async Task A_filter_that_makes_no_sense_is_rejected()
    {
        await using var h = await Seeded();
        CustomerMovementFilter[] invalid =
        [
            new(From: new DateOnly(2026, 2, 1), To: new DateOnly(2026, 1, 1)),
            new(Direction: "refund"),
            new(Currency: "DOLLARS"),
            new(Status: (MovementReviewStatus)9),
        ];

        foreach (var filter in invalid)
        {
            Assert.Equal("Import.Movement.InvalidFilter", (await Summary(h, filter)).Error.Code);
            Assert.Equal("Import.Movement.InvalidFilter", (await Movements(h, filter)).Error.Code);
        }
        Assert.Equal("Import.Movement.InvalidFilter", (await Movements(h, Everything, sort: "color")).Error.Code);
    }

    private async Task<FinancialTestHarness> Seeded()
    {
        var h = new FinancialTestHarness(_tenant);
        await h.SeedTenantAsync();
        await h.SeedCustomerAsync(_customer, name: "Assigned client");
        await h.SeedCustomerAsync(_other, name: "Other client");
        return h;
    }

    private async Task<ImportBatch> Batch(FinancialTestHarness h, Guid customer, int files = 1)
    {
        var batch = ImportBatch
            .Create(_tenant, customer, _user, Enumerable.Range(0, files).Select(_ => Guid.NewGuid()).ToArray())
            .Value;
        foreach (var document in batch.Documents)
            batch.MarkDocumentReady(document.Id);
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
        string currency = "USD",
        int documentIndex = 0,
        Guid? customer = null,
        int page = 1
    )
    {
        var movement = FinancialMovement
            .Create(
                _tenant,
                customer ?? _customer,
                batch.Documents[documentIndex].Id,
                date,
                description,
                amount,
                currency,
                direction,
                category,
                page
            )
            .Value;
        h.Movements.Add(movement);
        await h.Db.SaveChangesAsync();
        return movement;
    }

    private static async Task Analyzed(FinancialTestHarness h, ImportBatch batch, int index, StatementDetails? details)
    {
        var document = batch.Documents[index].Id;
        Assert.True(batch.StartProcessing(document).IsSuccess);
        Assert.True(batch.CompleteDocument(document, false, details).IsSuccess);
        await h.Db.SaveChangesAsync();
    }

    // Deja el texto tal como se guardaba antes del catálogo (el dominio ya no lo permite).
    private static async Task Legacy(FinancialTestHarness h, FinancialMovement movement, string stored)
    {
        h.Db.Entry(movement).Property(m => m.SuggestedCategory).CurrentValue = stored;
        await h.Db.SaveChangesAsync();
    }

    private Task<Result<CustomerInsightsSummaryView>> Summary(
        FinancialTestHarness h,
        CustomerMovementFilter filter,
        bool canViewAll = true,
        Guid? customer = null
    ) =>
        GetCustomerInsightsSummaryHandler.Handle(
            new GetCustomerInsightsSummaryQuery(_tenant, _user, customer ?? _customer, canViewAll, filter),
            h.Insights,
            h.Access,
            h.Visibility,
            CancellationToken.None
        );

    private Task<Result<PagedResult<FinancialMovementView>>> Movements(
        FinancialTestHarness h,
        CustomerMovementFilter filter,
        string? sort = null,
        int page = 1,
        int pageSize = 0,
        bool canViewAll = true
    ) =>
        ListCustomerMovementsHandler.Handle(
            new ListCustomerMovementsQuery(_tenant, _user, _customer, canViewAll, filter, sort, page, pageSize),
            h.Insights,
            h.Access,
            h.Visibility,
            CancellationToken.None
        );
}

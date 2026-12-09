using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Imports.Commands;
using TaxVision.FinancialInsights.Application.Imports.Processing;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Imports.Events;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Application;

public sealed class ImportProcessingCommandTests
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();

    [Fact]
    public async Task Completion_keeps_valid_suggestions_marks_review_and_records_usage_once()
    {
        await using var h = new FinancialTestHarness(_tenant);
        var (batch, document) = await Claimed(h);
        h.Db.AiProcessingReservations.Add(
            AiProcessingReservation.Create(_tenant, document, "m", DateTime.UtcNow).Value
        );
        await h.Db.SaveChangesAsync();

        var result = await Complete(
            h,
            document,
            [
                new SuggestedMovementInput("2026-01-02", "Deposit", 100, "USD", "credit", "Income", 1),
                new SuggestedMovementInput("02/01/2026", "Bad date", 5, "USD", "debit", "Fees", 1),
                new SuggestedMovementInput("2026-01-03", "Beyond pages", 5, "USD", "debit", "Fees", 9),
            ],
            needsReview: false
        );

        Assert.Equal(ImportDocumentStatus.NeedsReview, result.Value);
        Assert.Equal("Deposit", (await h.Db.FinancialMovements.SingleAsync()).Description);
        // Las dos sugerencias descartadas dejan rastro: el preparador sabe cuántas faltan.
        Assert.Equal(2, batch.Documents[0].DiscardedSuggestions);
        Assert.Equal(0, batch.Documents[0].UnreadPages);
        var reservation = await h.Db.AiProcessingReservations.SingleAsync();
        Assert.Equal(120, reservation.InputTokens);
        Assert.NotNull(reservation.CompletedAtUtc);
        Assert.IsType<ImportBatchCompletedDomainEvent>(Assert.Single(batch.DomainEvents));
    }

    [Fact]
    public async Task Completion_keeps_the_bank_the_last_four_and_the_period_the_model_read()
    {
        await using var h = new FinancialTestHarness(_tenant);
        var (batch, document) = await Claimed(h);

        await Complete(
            h,
            document,
            [new SuggestedMovementInput("2026-01-02", "Deposit", 100, "USD", "credit", "Income", 1)],
            needsReview: false,
            new StatementInput("Chase Bank", "····6789", "checking", "2026-01-01", "31/01/2026")
        );

        var saved = batch.Documents[0];
        Assert.Equal("Chase Bank", saved.InstitutionName);
        Assert.Equal("6789", saved.AccountLast4);
        Assert.Equal("checking", saved.AccountType);
        Assert.Equal(new DateOnly(2026, 1, 1), saved.StatementStart);
        // Una fecha que no viene en formato ISO no se adivina.
        Assert.Null(saved.StatementEnd);
    }

    [Fact]
    public async Task A_statement_that_overlaps_another_of_the_same_account_is_left_for_review()
    {
        await using var h = new FinancialTestHarness(_tenant);
        async Task<ImportDocument> Analyzed(string account, string start, string end)
        {
            var (batch, document) = await Claimed(h);
            await Complete(
                h,
                document,
                [new SuggestedMovementInput(start, "Deposit", 100, "USD", "credit", "Income", 1)],
                needsReview: false,
                new StatementInput("Chase", account, "checking", start, end)
            );
            return batch.Documents[0];
        }

        var january = await Analyzed("6789", "2026-01-01", "2026-01-31");
        var overlapping = await Analyzed("6789", "2026-01-15", "2026-02-14");
        var next = await Analyzed("6789", "2026-02-14", "2026-03-13");
        var otherAccount = await Analyzed("4321", "2026-01-01", "2026-01-31");

        Assert.Equal(ImportDocumentStatus.Completed, january.Status);
        Assert.Null(january.ReviewReason);
        Assert.Equal(ImportDocumentStatus.NeedsReview, overlapping.Status);
        Assert.Equal("OverlappingPeriod", overlapping.ReviewReason);
        // Un periodo que empieza el día en que termina el anterior no se solapa.
        Assert.Equal(ImportDocumentStatus.Completed, next.Status);
        Assert.Equal(ImportDocumentStatus.Completed, otherAccount.Status);
        // No se descarta nada: los movimientos del estado solapado quedan guardados.
        Assert.Equal(4, await h.Db.FinancialMovements.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task A_document_no_longer_processing_is_left_untouched()
    {
        await using var h = new FinancialTestHarness(_tenant);
        var (_, document) = await Claimed(h);
        await Stop(h, document, ImportDocumentStop.Fail, "Interrupted");

        var late = await Complete(
            h,
            document,
            [new SuggestedMovementInput("2026-01-02", "Deposit", 100, "USD", "credit", "Income", 1)],
            needsReview: false
        );

        Assert.Equal("Import.InvalidTransition", late.Error.Code);
        Assert.Empty(await h.Db.FinancialMovements.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task Pages_the_model_could_not_read_are_kept_on_the_document()
    {
        await using var h = new FinancialTestHarness(_tenant);
        var (batch, document) = await Claimed(h);

        var result = await CompleteImportDocumentHandler.Handle(
            new CompleteImportDocumentCommand(
                _tenant,
                document,
                [new SuggestedMovementInput("2026-01-02", "Deposit", 100, "USD", "credit", "Income", 1)],
                NeedsReview: false,
                PageCount: 8,
                InputTokens: 1,
                OutputTokens: 1,
                UnreadPages: 3
            ),
            h.Batches,
            h.Movements,
            h.Reservations,
            h.Db,
            CancellationToken.None
        );

        Assert.Equal(ImportDocumentStatus.NeedsReview, result.Value);
        Assert.Equal(3, batch.Documents[0].UnreadPages);
        Assert.Equal(1, await h.Db.FinancialMovements.CountAsync());
    }

    // Un reinicio en plena llamada a la IA dejaba el cupo tomado y el documento sin poder reintentarse.
    [Fact]
    public async Task An_interrupted_document_frees_its_quota_and_can_be_retried()
    {
        await using var h = new FinancialTestHarness(_tenant);
        var (batch, document) = await Claimed(h);
        h.Db.AiProcessingReservations.Add(
            AiProcessingReservation.Create(_tenant, document, "m", DateTime.UtcNow).Value
        );
        await h.Db.SaveChangesAsync();

        var stopped = await Stop(h, document, ImportDocumentStop.Fail, "Interrupted", releaseReservation: true);

        Assert.Equal(ImportDocumentStatus.Failed, stopped.Value);
        Assert.Empty(await h.Db.AiProcessingReservations.IgnoreQueryFilters().ToListAsync());
        var attempted = await h.Reservations.ExistsForDocumentAsync(_tenant, document);
        Assert.True(batch.RetryDocument(document, attempted).IsSuccess);
    }

    [Fact]
    public async Task Stopping_never_gives_back_quota_already_used_or_not_asked_for()
    {
        await using var h = new FinancialTestHarness(_tenant);
        var (_, used) = await Claimed(h);
        var (_, kept) = await Claimed(h);
        var billed = AiProcessingReservation.Create(_tenant, used, "m", DateTime.UtcNow).Value;
        billed.RecordUsage(10, 5);
        h.Db.AiProcessingReservations.AddRange(
            billed,
            AiProcessingReservation.Create(_tenant, kept, "m", DateTime.UtcNow).Value
        );
        await h.Db.SaveChangesAsync();

        await Stop(h, used, ImportDocumentStop.Fail, "Interrupted", releaseReservation: true);
        await Stop(h, kept, ImportDocumentStop.Fail, "ProcessingError");

        Assert.Equal(2, await h.Db.AiProcessingReservations.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task Stops_go_through_the_aggregate()
    {
        await using var h = new FinancialTestHarness(_tenant);
        var (batch, document) = await Claimed(h);

        Assert.Equal(
            ImportDocumentStatus.Ready,
            (await Stop(h, document, ImportDocumentStop.ReturnToQueue, "EntitlementsPending")).Value
        );
        batch.StartProcessing(document);
        Assert.Equal(
            ImportDocumentStatus.NeedsReview,
            (await Stop(h, document, ImportDocumentStop.HoldForReview, "AccessChanged")).Value
        );
        Assert.Equal(
            "Import.DocumentNotFound",
            (await Stop(h, Guid.NewGuid(), ImportDocumentStop.Fail, "x")).Error.Code
        );
    }

    [Fact]
    public async Task Portal_batches_remember_their_source()
    {
        await using var h = new FinancialTestHarness(_tenant);
        await h.SeedTenantAsync();
        await h.SeedCustomerAsync(_customer);

        var created = await CreatePortalImportBatchHandler.Handle(
            new CreatePortalImportBatchCommand(_tenant, Guid.NewGuid(), _customer, [Guid.NewGuid()], true),
            h.Batches,
            h.Access,
            h.Entitlements,
            h.Files,
            h.Db,
            h.Bus,
            CancellationToken.None
        );

        Assert.Equal(
            ImportBatchSource.Portal,
            (await h.Db.ImportBatches.IgnoreQueryFilters().SingleAsync(b => b.Id == created.Value.Id)).Source
        );
    }

    private async Task<(ImportBatch Batch, Guid Document)> Claimed(FinancialTestHarness h)
    {
        var batch = ImportBatch.Create(_tenant, _customer, Guid.NewGuid(), [Guid.NewGuid()]).Value;
        var document = batch.Documents[0].Id;
        batch.MarkDocumentReady(document);
        batch.StartProcessing(document);
        await h.Batches.TryAddAsync(batch, CancellationToken.None);
        return (batch, document);
    }

    private Task<BuildingBlocks.Results.Result<ImportDocumentStatus>> Complete(
        FinancialTestHarness h,
        Guid document,
        IReadOnlyList<SuggestedMovementInput> movements,
        bool needsReview,
        StatementInput? statement = null
    ) =>
        CompleteImportDocumentHandler.Handle(
            new CompleteImportDocumentCommand(
                _tenant,
                document,
                movements,
                needsReview,
                PageCount: 2,
                InputTokens: 120,
                OutputTokens: 40,
                statement
            ),
            h.Batches,
            h.Movements,
            h.Reservations,
            h.Db,
            CancellationToken.None
        );

    private Task<BuildingBlocks.Results.Result<ImportDocumentStatus>> Stop(
        FinancialTestHarness h,
        Guid document,
        ImportDocumentStop stop,
        string reason,
        bool releaseReservation = false
    ) =>
        StopImportDocumentHandler.Handle(
            new StopImportDocumentCommand(_tenant, document, stop, reason, releaseReservation),
            h.Batches,
            h.Reservations,
            h.Db,
            CancellationToken.None
        );
}

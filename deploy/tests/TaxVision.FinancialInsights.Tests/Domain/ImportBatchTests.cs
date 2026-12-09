using BuildingBlocks.Domain;
using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Tests.Domain;

public sealed class ImportBatchTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    [Fact]
    public void Create_rejects_duplicate_empty_and_oversized_file_lists_without_throwing()
    {
        var file = Guid.NewGuid();

        Assert.Equal("Import.InvalidBatch", ImportBatch.Create(Tenant, Customer, User, [file, file]).Error.Code);
        Assert.Equal("Import.InvalidBatch", ImportBatch.Create(Tenant, Customer, User, []).Error.Code);
        Assert.Equal("Import.InvalidBatch", ImportBatch.Create(Tenant, Customer, User, null).Error.Code);
        Assert.Equal("Import.InvalidBatch", ImportBatch.Create(Tenant, Customer, User, [Guid.Empty]).Error.Code);
        Assert.Equal(
            "Import.InvalidBatch",
            ImportBatch
                .Create(Tenant, Customer, User, Enumerable.Range(0, 21).Select(_ => Guid.NewGuid()).ToArray())
                .Error.Code
        );
    }

    [Fact]
    public void Create_requires_tenant_customer_and_creator()
    {
        var files = new[] { Guid.NewGuid() };

        Assert.Equal("Import.TenantRequired", ImportBatch.Create(Guid.Empty, Customer, User, files).Error.Code);
        Assert.Equal("Import.CustomerRequired", ImportBatch.Create(Tenant, Guid.Empty, User, files).Error.Code);
        Assert.Equal("Import.CreatorRequired", ImportBatch.Create(Tenant, Customer, Guid.Empty, files).Error.Code);
    }

    [Fact]
    public void Create_registers_twenty_files_awaiting_scan_in_the_same_tenant()
    {
        var files = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToArray();

        var batch = ImportBatch.Create(Tenant, Customer, User, files).Value;

        Assert.Equal(Tenant, batch.TenantId);
        Assert.Equal(20, batch.Documents.Count);
        Assert.All(batch.Documents, d => Assert.Equal(ImportDocumentStatus.AwaitingScan, d.Status));
        Assert.All(batch.Documents, d => Assert.Equal(Tenant, d.TenantId));
        Assert.All(batch.Documents, d => Assert.Equal(batch.Id, d.BatchId));
    }

    [Fact]
    public void Tenant_cannot_move_once_assigned()
    {
        var batch = NewBatch(out _);
        var other = Guid.NewGuid();

        Assert.Equal("Import.TenantImmutable", batch.SetTenant(other).Error.Code);
        ((ITenantOwned)batch).SetTenant(other);
        ((ITenantOwned)batch.Documents[0]).SetTenant(other);

        Assert.Equal(Tenant, batch.TenantId);
        Assert.Equal(Tenant, batch.Documents[0].TenantId);
        Assert.True(batch.SetTenant(Tenant).IsSuccess);
    }

    [Fact]
    public void Scan_transitions_are_explicit_and_idempotent()
    {
        var batch = NewBatch(out var file);

        Assert.True(batch.MarkFileReady(file).IsSuccess);
        Assert.Equal("Import.InvalidTransition", batch.MarkFileReady(file).Error.Code);
        Assert.Equal("Import.InvalidTransition", batch.RejectFile(file, "Infected").Error.Code);
        Assert.Equal("Import.DocumentNotFound", batch.MarkFileReady(Guid.NewGuid()).Error.Code);
        Assert.Equal(ImportDocumentStatus.Ready, batch.Documents[0].Status);
    }

    [Fact]
    public void Rejection_keeps_the_reason_and_needs_one()
    {
        var batch = NewBatch(out var file);

        Assert.Equal("Import.FailureReasonRequired", batch.RejectFile(file, " ").Error.Code);
        Assert.True(batch.RejectFile(file, "Infected").IsSuccess);
        Assert.Equal(ImportDocumentStatus.Rejected, batch.Documents[0].Status);
        Assert.Equal("Infected", batch.Documents[0].FailureReason);
    }

    [Fact]
    public void Processing_outcomes_only_apply_to_a_claimed_document()
    {
        var batch = NewBatch(out var file);
        var document = batch.Documents[0].Id;

        Assert.Equal("Import.InvalidTransition", batch.CompleteDocument(document, needsReview: false).Error.Code);
        Assert.Equal("Import.InvalidTransition", batch.StartProcessing(document).Error.Code);
        batch.MarkFileReady(file);
        Assert.True(batch.StartProcessing(document).IsSuccess);
        Assert.True(batch.CompleteDocument(document, needsReview: true).IsSuccess);
        Assert.Equal(ImportDocumentStatus.NeedsReview, batch.Documents[0].Status);
        Assert.Equal("Import.InvalidTransition", batch.FailDocument(document, "Late").Error.Code);
    }

    [Fact]
    public void A_claimed_document_can_return_to_the_queue_hold_or_fail()
    {
        var batch = ReadyBatch(out var document);
        batch.StartProcessing(document);
        Assert.True(batch.ReturnDocumentToQueue(document).IsSuccess);
        Assert.Equal(ImportDocumentStatus.Ready, batch.Documents[0].Status);

        batch.StartProcessing(document);
        Assert.True(batch.HoldDocumentForReview(document, "TenantAiLimit").IsSuccess);
        Assert.Equal(ImportDocumentStatus.NeedsReview, batch.Documents[0].Status);
        Assert.Equal("TenantAiLimit", batch.Documents[0].FailureReason);
    }

    // No existe reprocesar: una corrección manual nunca se pisa con otra lectura de la IA.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_analyzed_document_is_never_retried_or_processed_again(bool needsReview)
    {
        var batch = ReadyBatch(out var document);
        batch.StartProcessing(document);
        batch.CompleteDocument(document, needsReview);

        Assert.Equal("Import.NotRetryable", batch.RetryDocument(document, inferenceAttempted: true).Error.Code);
        Assert.Equal("Import.NotRetryable", batch.RetryDocument(document, inferenceAttempted: false).Error.Code);
        Assert.Equal("Import.InvalidTransition", batch.StartProcessing(document).Error.Code);
    }

    [Fact]
    public void A_ready_document_remembers_the_content_of_its_file_only_with_a_real_hash()
    {
        var files = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var batch = ImportBatch.Create(Tenant, Customer, User, files).Value;
        var hash = new string('a', 60) + "0F9c";

        batch.MarkFileReady(files[0], "  " + hash.ToUpperInvariant() + " ");
        batch.MarkFileReady(files[1], "not-a-hash");

        Assert.Equal(hash.ToLowerInvariant(), batch.Documents[0].ContentHash);
        Assert.Null(batch.Documents[1].ContentHash);
        Assert.All(batch.Documents, d => Assert.Equal(ImportDocumentStatus.Ready, d.Status));
    }

    [Fact]
    public void Only_a_document_that_may_have_movements_holds_its_content()
    {
        var files = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
        var batch = ImportBatch.Create(Tenant, Customer, User, files).Value;
        var documents = batch.Documents;
        batch.RejectFile(files[1], "Infected");
        foreach (var document in documents.Skip(2))
        {
            batch.MarkDocumentReady(document.Id);
            batch.StartProcessing(document.Id);
        }
        batch.FailDocument(documents[2].Id, "ProcessingError");
        batch.HoldDocumentForReview(documents[3].Id, "TenantAiLimit");
        batch.CompleteDocument(documents[4].Id, needsReview: false);
        batch.CompleteDocument(documents[5].Id, needsReview: true);

        // En cola, analizado o analizado con dudas: ya tiene o tendrá movimientos.
        Assert.Equal([true, false, false, false, true, true], documents.Select(d => d.HoldsContent).ToArray());
    }

    [Fact]
    public void An_analyzed_document_can_be_left_for_review_with_its_reason()
    {
        var batch = ImportBatch.Create(Tenant, Customer, User, [Guid.NewGuid()]).Value;
        var document = batch.Documents[0];
        batch.MarkDocumentReady(document.Id);
        batch.StartProcessing(document.Id);

        batch.CompleteDocument(document.Id, false, null, ImportDocument.OverlappingPeriodReason);

        Assert.Equal(ImportDocumentStatus.NeedsReview, document.Status);
        Assert.Equal("OverlappingPeriod", document.ReviewReason);
        Assert.Null(document.FailureReason);
        Assert.True(document.HoldsContent);
    }

    // Cupo agotado, respuesta cortada o acceso retirado pasan solos: el documento no tiene por qué subirse otra vez.
    [Theory]
    [InlineData("TenantAiLimit")]
    [InlineData("OpenAiIncomplete")]
    [InlineData("AccessChanged")]
    public void A_document_held_for_a_passing_cause_can_go_back_to_the_queue(string reason)
    {
        var batch = ReadyBatch(out var document);
        batch.StartProcessing(document);
        batch.HoldDocumentForReview(document, reason);

        Assert.True(batch.Documents[0].CanRetry);
        Assert.Equal(
            "Import.InferenceAlreadyAttempted",
            batch.RetryDocument(document, inferenceAttempted: true).Error.Code
        );
        Assert.True(batch.RetryDocument(document, inferenceAttempted: false).IsSuccess);
        Assert.Equal(ImportDocumentStatus.Ready, batch.Documents[0].Status);
        Assert.Null(batch.Documents[0].FailureReason);
        Assert.Null(batch.CompletionNotifiedAtUtc);
    }

    // El mismo documento se detendría igual: reintentar no sirve.
    [Theory]
    [InlineData("DocumentLimit")]
    [InlineData("VisionPageLimit")]
    [InlineData("NoReadableContent")]
    public void A_document_held_for_what_it_is_cannot_be_retried(string reason)
    {
        var batch = ReadyBatch(out var document);
        batch.StartProcessing(document);
        batch.HoldDocumentForReview(document, reason);

        Assert.False(batch.Documents[0].CanRetry);
        Assert.Equal("Import.NotRetryable", batch.RetryDocument(document, inferenceAttempted: false).Error.Code);
    }

    [Fact]
    public void An_analyzed_document_remembers_what_could_not_be_read()
    {
        var batch = ReadyBatch(out var document);
        batch.StartProcessing(document);

        batch.CompleteDocument(document, needsReview: false, gaps: new DocumentReadGaps(4, 2));

        var read = batch.Documents[0];
        // Con huecos nunca queda como completo, aunque la lectura no pidiera revisión.
        Assert.Equal(ImportDocumentStatus.NeedsReview, read.Status);
        Assert.Equal(4, read.UnreadPages);
        Assert.Equal(2, read.DiscardedSuggestions);
        Assert.False(read.CanRetry);
    }

    [Fact]
    public void Retry_is_only_allowed_for_failed_documents_without_an_inference_attempt()
    {
        var batch = ReadyBatch(out var document);

        Assert.Equal("Import.NotRetryable", batch.RetryDocument(document, inferenceAttempted: false).Error.Code);
        batch.StartProcessing(document);
        batch.FailDocument(document, "StorageDownload");
        Assert.Equal(
            "Import.InferenceAlreadyAttempted",
            batch.RetryDocument(document, inferenceAttempted: true).Error.Code
        );
        Assert.True(batch.RetryDocument(document, inferenceAttempted: false).IsSuccess);
        Assert.Equal(ImportDocumentStatus.Ready, batch.Documents[0].Status);
        Assert.Null(batch.Documents[0].FailureReason);
    }

    private static ImportBatch NewBatch(out Guid file)
    {
        file = Guid.NewGuid();
        return ImportBatch.Create(Tenant, Customer, User, [file]).Value;
    }

    private static ImportBatch ReadyBatch(out Guid document)
    {
        var batch = NewBatch(out var file);
        batch.MarkFileReady(file);
        document = batch.Documents[0].Id;
        return batch;
    }
}

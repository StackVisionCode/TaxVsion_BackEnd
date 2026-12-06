using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Signature.Application.Admin;
using TaxVision.Signature.Application.Audit;
using TaxVision.Signature.Application.Delivery;
using TaxVision.Signature.Application.Sealing;
using Xunit;

namespace TaxVision.Signature.Tests.Application;

/// <summary>
/// Las 7 reparaciones de plataforma validan oficina y motivo antes de tocar datos (sin dependencias: si las usaran,
/// fallarían). Las dos de auditoría admiten oficina nula (todas las oficinas).
/// </summary>
public sealed class SignatureRepairCommandsTests
{
    private const string Reason = "Reseal after the certificate fix";

    [Fact]
    public async Task Reseal_requires_reason() =>
        AssertValidation(
            await ResealSignatureRequestHandler.Handle(
                new ResealSignatureRequestCommand(Guid.NewGuid(), Guid.NewGuid(), ""),
                null!,
                null!,
                null!,
                null!,
                NullLogger<ResealSignatureRequestCommand>.Instance,
                CancellationToken.None
            )
        );

    [Fact]
    public async Task Reseal_rejects_an_empty_tenant() =>
        AssertValidation(
            await ResealSignatureRequestHandler.Handle(
                new ResealSignatureRequestCommand(Guid.Empty, Guid.NewGuid(), Reason),
                null!,
                null!,
                null!,
                null!,
                NullLogger<ResealSignatureRequestCommand>.Instance,
                CancellationToken.None
            )
        );

    [Fact]
    public async Task Reconcile_requires_reason() =>
        AssertValidation(
            await ReconcileCompletionHandler.Handle(
                new ReconcileCompletionCommand(Guid.NewGuid(), Guid.NewGuid(), false, true, "short"),
                null!,
                null!,
                null!,
                null!,
                null!,
                NullLogger<ReconcileCompletionCommand>.Instance,
                CancellationToken.None
            )
        );

    [Fact]
    public async Task Portal_copies_backfill_requires_reason() =>
        AssertValidation(
            await BackfillCustomerPortalCopiesHandler.Handle(
                new BackfillCustomerPortalCopiesCommand(Guid.NewGuid(), true, null!),
                null!,
                null!,
                null!,
                null!,
                NullLogger<BackfillCustomerPortalCopiesCommand>.Instance,
                CancellationToken.None
            )
        );

    [Fact]
    public async Task Redeclare_rejects_an_empty_tenant() =>
        AssertValidation(
            await RedeclareFileSourcesHandler.Handle(
                new RedeclareFileSourcesCommand(Guid.Empty, true, Reason),
                null!,
                null!,
                null!,
                null!,
                null!,
                null!,
                NullLogger<RedeclareFileSourcesCommand>.Instance,
                CancellationToken.None
            )
        );

    [Fact]
    public async Task Reassign_requires_reason() =>
        AssertValidation(
            await ReassignSealedDocumentOwnersHandler.Handle(
                new ReassignSealedDocumentOwnersCommand(Guid.NewGuid(), true, "  "),
                null!,
                null!,
                null!,
                NullLogger<ReassignSealedDocumentOwnersCommand>.Instance,
                CancellationToken.None
            )
        );

    [Fact]
    public async Task Sealed_audit_backfill_requires_reason_even_for_all_offices() =>
        AssertValidation(
            await BackfillSealedAuditLinesHandler.Handle(
                new BackfillSealedAuditLinesCommand(null, true, ""),
                null!,
                null!,
                null!,
                null!,
                NullLogger<BackfillSealedAuditLinesCommand>.Instance,
                CancellationToken.None
            )
        );

    [Fact]
    public async Task Completed_audit_backfill_requires_reason_even_for_all_offices() =>
        AssertValidation(
            await BackfillCompletedAuditLinesHandler.Handle(
                new BackfillCompletedAuditLinesCommand(null, true, ""),
                null!,
                TimeProvider.System,
                null!,
                NullLogger<BackfillCompletedAuditLinesCommand>.Instance,
                CancellationToken.None
            )
        );

    private static void AssertValidation<T>(Result<T> result)
    {
        Assert.True(result.IsFailure);
        Assert.Equal("Validation.Failed", result.Error.Code);
    }
}

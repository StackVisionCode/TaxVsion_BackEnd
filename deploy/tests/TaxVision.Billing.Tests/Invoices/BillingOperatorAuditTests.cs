using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Billing.Application.Abstractions;
using TaxVision.Billing.Application.Invoices.RedeclareFileSources;
using TaxVision.Billing.Application.Platform;
using TaxVision.Billing.Tests.Fakes;
using TaxVision.Billing.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Billing.Tests.Invoices;

/// <summary>V2-F2-L10: la reposición de Billing deja un registro durable con motivo, oficina y conteos.</summary>
public sealed class BillingOperatorAuditTests
{
    private const string Reason = "Backfill after the storage migration";
    private static readonly Guid Tenant = Guid.Parse("7c9f1e3a-4d5b-4c8f-a01b-2c3d4e5f6a71");

    // Dos facturas: una con solo el PDF y otra con PDF y pagado distintos.
    private static readonly List<InvoicePdfFileRow> Rows =
    [
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null),
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()),
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Redeclare_records_reason_tenant_dry_run_and_counts(bool dryRun)
    {
        var bus = new FakeMessageBus();

        var result = await RedeclareAsync(bus, dryRun, Reason, OperatorStamps.Operator);

        Assert.True(result.IsSuccess);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(BillingOperatorAudit.FileSourcesRedeclared, record.Action);
        Assert.Equal(BillingOperatorAudit.RepairResource, record.ResourceType);
        Assert.Equal(Tenant.ToString(), record.ResourceId);
        Assert.Equal(Tenant, record.TargetTenantId);
        Assert.Equal(Reason, record.Reason);
        Assert.Equal(OperatorStamps.OperatorId, record.OperatorUserId);
        Assert.Equal(
            $"{{\"dryRun\":{(dryRun ? "true" : "false")},\"resourcesScanned\":2,\"filesDeclared\":3}}",
            record.AfterJson
        );
        // Nunca ids de facturas, clientes ni archivos.
        foreach (var row in Rows)
        {
            Assert.DoesNotContain(row.InvoiceId.ToString(), record.AfterJson);
            Assert.DoesNotContain(row.CustomerId.ToString(), record.AfterJson);
            Assert.DoesNotContain(row.PdfFileId!.Value.ToString(), record.AfterJson);
        }
    }

    [Fact]
    public async Task Invalid_reason_leaves_no_record()
    {
        var bus = new FakeMessageBus();

        var result = await RedeclareAsync(bus, false, "short", OperatorStamps.Operator);

        Assert.True(result.IsFailure);
        OperatorStamps.NoAudit(bus.Published);
    }

    [Fact]
    public async Task Without_stamp_there_is_no_record()
    {
        var bus = new FakeMessageBus();

        var result = await RedeclareAsync(bus, false, Reason, stamp: null);

        Assert.True(result.IsSuccess);
        OperatorStamps.NoAudit(bus.Published);
    }

    private static Task<Result<RedeclaredFileSourcesReport>> RedeclareAsync(
        FakeMessageBus bus,
        bool dryRun,
        string reason,
        PlatformOperatorStamp? stamp
    ) =>
        RedeclareFileSourcesHandler.Handle(
            new RedeclareFileSourcesCommand(Tenant, dryRun, reason, stamp),
            new RowsReader(),
            new NoopPagePublisher(),
            new NoopCorrelationContext(),
            TimeProvider.System,
            bus,
            NullLogger<RedeclareFileSourcesCommand>.Instance,
            CancellationToken.None
        );

    private sealed class RowsReader : IInvoicePdfFileReader
    {
        public Task<IReadOnlyList<InvoicePdfFileRow>> ListPageAsync(
            Guid tenantId,
            int skip,
            int take,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<InvoicePdfFileRow>>(Rows.Skip(skip).Take(take).ToList());

        public Task<IReadOnlyList<InvoicePdfFileRow>> ListByFileIdsAsync(
            Guid tenantId,
            IReadOnlyCollection<Guid> fileIds,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class NoopPagePublisher : IIntegrationEventPagePublisher
    {
        public Task PublishPageAsync(IReadOnlyList<IIntegrationEvent> events, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}

using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Documents.Application.Generations.ClientFormSummary;
using TaxVision.Documents.Application.Purge;
using TaxVision.Documents.Domain.Generations;
using TaxVision.Documents.Domain.ValueObjects;
using TaxVision.Documents.Infrastructure.Persistence;
using TaxVision.Documents.Infrastructure.Purge;
using Xunit;

namespace TaxVision.Documents.Tests.Integration;

/// <summary>PB-07: "Delete client" borra los documentos generados del cliente; los demás quedan. Oficina propia.</summary>
public sealed class DocumentsCustomerErasureConsumerTests : IAsyncLifetime
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _customerId = Guid.NewGuid();
    private readonly Guid _otherCustomerId = Guid.NewGuid();
    private readonly Guid _erasureId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await using var db = NewContext();
        db.DocumentGenerations.AddRange(
            Generation(GenerateClientFormSummaryDocumentHandler.OwnerTypeCustomer, _customerId, "ClientFormSummary"),
            Generation(GenerateClientFormSummaryDocumentHandler.OwnerTypeCustomer, _customerId, "ClientFormSummary"),
            Generation(
                GenerateClientFormSummaryDocumentHandler.OwnerTypeCustomer,
                _otherCustomerId,
                "ClientFormSummary"
            ),
            Generation("Invoice", Guid.NewGuid(), "Invoice")
        );
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await db.DocumentGenerations.IgnoreQueryFilters().Where(g => g.TenantId == _tenantId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Deletes_the_customer_documents_and_keeps_the_others()
    {
        var ack = await RunAsync(_tenantId, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Documents", ack.Service);
        Assert.Equal(_erasureId, ack.ErasureId);
        Assert.Equal(2, ack.DeletedRecords);
        Assert.Equal(0, ack.AnonymizedRecords);

        await using var db = NewContext();
        var owners = await db
            .DocumentGenerations.IgnoreQueryFilters()
            .Where(g => g.TenantId == _tenantId)
            .Select(g => g.Owner.OwnerId)
            .ToListAsync();
        Assert.Equal(2, owners.Count);
        Assert.DoesNotContain(_customerId, owners);
        Assert.Contains(_otherCustomerId, owners);
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        await RunAsync(_tenantId, attempt: 1);

        var retry = await RunAsync(_tenantId, attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.DeletedRecords);
    }

    [Fact]
    public async Task Platform_tenant_is_ignored()
    {
        var ack = await RunAsync(PlatformTenant.Id, attempt: 1);

        Assert.Null(ack);
    }

    private async Task<CustomerErasureStepCompletedIntegrationEvent?> RunAsync(Guid tenantId, int attempt)
    {
        await using var db = NewContext();
        return await DocumentsCustomerErasureConsumer.Handle(
            new CustomerErasureRequestedIntegrationEvent
            {
                TenantId = tenantId,
                CustomerId = _customerId,
                ErasureId = _erasureId,
                RequestedByUserId = Guid.NewGuid(),
                RequestedAtUtc = DateTime.UtcNow,
                Attempt = attempt,
            },
            new DocumentsCustomerErasureParticipant(db),
            db,
            NullLogger<ICustomerErasureParticipant>.Instance,
            CancellationToken.None
        );
    }

    private DocumentGeneration Generation(string ownerType, Guid ownerId, string type) =>
        DocumentGeneration
            .Request(
                _tenantId,
                DocumentType.Create(type).Value,
                TemplateKey.Create("erasure.probe.v1").Value,
                1,
                DocumentOutputFormat.Pdf,
                new GenerationOwner(ownerType, ownerId),
                "tasks",
                1,
                DocumentPriority.High,
                $"erasure-{Guid.NewGuid():N}",
                "corr-erasure",
                null,
                DateTime.UtcNow
            )
            .Value;

    private static DocumentsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<DocumentsDbContext>()
                .UseSqlServer(DocumentsIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}

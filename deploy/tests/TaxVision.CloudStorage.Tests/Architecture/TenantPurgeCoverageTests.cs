using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Legal;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Purge;
using Wolverine.Runtime;

namespace TaxVision.CloudStorage.Tests.Architecture;

/// <summary>V2-F5-L11: toda tabla con TenantId se borra o se conserva a propósito, y el acuse sale al broker.</summary>
public sealed class TenantPurgeCoverageTests(CloudStorageRoutingHostFactory factory)
    : IClassFixture<CloudStorageRoutingHostFactory>
{
    [Fact]
    public void Every_tenant_table_is_purged_or_retained()
    {
        using var db = new CloudStorageDbContext(
            new DbContextOptionsBuilder<CloudStorageDbContext>()
                .UseSqlServer("Server=127.0.0.1,1;Database=unused")
                .Options,
            new NoTenant()
        );
        var covered = CloudStorageTenantPurgeParticipant
            .PurgedEntities.Concat(CloudStorageTenantPurgeParticipant.RetainedEntities.Keys)
            .ToHashSet();

        var missing = db
            .Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty("TenantId") is not null && !covered.Contains(e.ClrType))
            .Select(e => e.ClrType.Name)
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Dmca_notices_are_retained_as_a_legal_record()
    {
        Assert.Equal(
            TenantPurgeLegalExceptions.LegalRecords,
            CloudStorageTenantPurgeParticipant.RetainedEntities[typeof(DmcaNotice)]
        );
        Assert.DoesNotContain(typeof(DmcaNotice), CloudStorageTenantPurgeParticipant.PurgedEntities);
    }

    [Fact]
    public void Saas_receipts_and_legal_records_are_the_legal_exceptions()
    {
        Assert.Equal(
            new[] { TenantPurgeLegalExceptions.TaxOffixSaasReceipts, TenantPurgeLegalExceptions.LegalRecords },
            TenantPurgeLegalExceptions.CodesFor(CloudStorageTenantPurgeParticipant.ServiceName)
        );
        Assert.Contains(typeof(FileObject), CloudStorageTenantPurgeParticipant.PurgedEntities);
    }

    [Fact]
    public void Acknowledgement_is_routed_to_the_broker()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var message = new TenantPurgeStepCompletedIntegrationEvent
        {
            PurgedTenantId = Guid.NewGuid(),
            PurgeRunId = Guid.NewGuid(),
            Service = CloudStorageTenantPurgeParticipant.ServiceName,
            CompletedAtUtc = DateTime.UtcNow,
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}

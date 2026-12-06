using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Signature.Domain.Audit;
using TaxVision.Signature.Domain.Consents;
using TaxVision.Signature.Infrastructure.Persistence;
using TaxVision.Signature.Infrastructure.Purge;
using Wolverine.Runtime;

namespace TaxVision.Signature.Tests.Architecture;

/// <summary>V2-F5-L11: toda tabla con TenantId se borra o se conserva a propósito, y el acuse sale al broker.</summary>
public sealed class TenantPurgeCoverageTests(SignatureRoutingHostFactory factory)
    : IClassFixture<SignatureRoutingHostFactory>
{
    [Fact]
    public void Every_tenant_table_is_purged_or_retained()
    {
        using var db = new SignatureDbContext(
            new DbContextOptionsBuilder<SignatureDbContext>()
                .UseSqlServer("Server=127.0.0.1,1;Database=unused")
                .Options,
            new NoTenant()
        );
        var covered = SignatureTenantPurgeParticipant
            .PurgedEntities.Concat(SignatureTenantPurgeParticipant.RetainedEntities.Keys)
            .ToHashSet();

        var missing = db
            .Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty("TenantId") is not null && !covered.Contains(e.ClrType))
            .Select(e => e.ClrType.Name)
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Esign_evidence_is_retained_as_a_legal_record()
    {
        Assert.Contains(typeof(SignatureAuditEvent), SignatureTenantPurgeParticipant.RetainedEntities.Keys);
        Assert.Contains(typeof(ConsentEvent), SignatureTenantPurgeParticipant.RetainedEntities.Keys);
        Assert.DoesNotContain(typeof(SignatureAuditEvent), SignatureTenantPurgeParticipant.PurgedEntities);
        Assert.DoesNotContain(typeof(ConsentEvent), SignatureTenantPurgeParticipant.PurgedEntities);
        Assert.Equal(
            TenantPurgeLegalExceptions.LegalRecords,
            SignatureTenantPurgeParticipant.RetainedEntities[typeof(SignatureAuditEvent)]
        );
        Assert.Equal(
            TenantPurgeLegalExceptions.LegalRecords,
            SignatureTenantPurgeParticipant.RetainedEntities[typeof(ConsentEvent)]
        );
        Assert.Equal(
            [TenantPurgeLegalExceptions.LegalRecords],
            TenantPurgeLegalExceptions.CodesFor(SignatureTenantPurgeParticipant.ServiceName)
        );
    }

    [Fact]
    public void Acknowledgement_is_routed_to_the_broker()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var message = new TenantPurgeStepCompletedIntegrationEvent
        {
            PurgedTenantId = Guid.NewGuid(),
            PurgeRunId = Guid.NewGuid(),
            Service = SignatureTenantPurgeParticipant.ServiceName,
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

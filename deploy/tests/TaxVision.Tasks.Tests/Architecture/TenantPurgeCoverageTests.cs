using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Tasks.ClientForms.Domain.Consents;
using TaxVision.Tasks.ClientForms.Domain.Requests;
using TaxVision.Tasks.ClientForms.Domain.Templates;
using TaxVision.Tasks.ClientForms.Domain.Versions;
using TaxVision.Tasks.Infrastructure.Persistence;
using TaxVision.Tasks.Infrastructure.Purge;
using Wolverine.Runtime;

namespace TaxVision.Tasks.Tests.Architecture;

/// <summary>V2-F5-L11: toda tabla con TenantId se borra o se conserva a propósito, y el acuse sale al broker.</summary>
public sealed class TenantPurgeCoverageTests(TasksRoutingHostFactory factory) : IClassFixture<TasksRoutingHostFactory>
{
    [Fact]
    public void Every_tenant_table_is_purged_or_retained()
    {
        using var db = new TasksDbContext(
            new DbContextOptionsBuilder<TasksDbContext>().UseSqlServer("Server=127.0.0.1,1;Database=unused").Options,
            new NoTenant()
        );
        var covered = TasksTenantPurgeParticipant
            .PurgedEntities.Concat(TasksTenantPurgeParticipant.RetainedEntities.Keys)
            .ToHashSet();

        var missing = db
            .Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty("TenantId") is not null && !covered.Contains(e.ClrType))
            .Select(e => e.ClrType.Name)
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Form_consent_records_are_retained_as_a_legal_record()
    {
        Assert.Contains(typeof(FormConsentRecord), TasksTenantPurgeParticipant.RetainedEntities.Keys);
        Assert.DoesNotContain(typeof(FormConsentRecord), TasksTenantPurgeParticipant.PurgedEntities);
        Assert.Equal(
            TenantPurgeLegalExceptions.LegalRecords,
            TasksTenantPurgeParticipant.RetainedEntities[typeof(FormConsentRecord)]
        );
        Assert.Equal(
            [TenantPurgeLegalExceptions.LegalRecords],
            TenantPurgeLegalExceptions.CodesFor(TasksTenantPurgeParticipant.ServiceName)
        );
    }

    [Fact]
    public void Parents_of_a_kept_consent_record_are_kept_by_foreign_key()
    {
        Assert.Equal(
            new[] { typeof(FormRequest), typeof(ConsentNotice), typeof(FormTemplateVersion), typeof(FormTemplate) }
                .OrderBy(t => t.Name)
                .ToArray(),
            TasksTenantPurgeParticipant.KeptWhileReferenced.Keys.OrderBy(t => t.Name).ToArray()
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
            Service = TasksTenantPurgeParticipant.ServiceName,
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

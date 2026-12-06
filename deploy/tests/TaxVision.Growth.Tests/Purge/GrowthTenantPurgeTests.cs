extern alias BbTesting;

using System.Runtime.CompilerServices;
using BbTesting::TaxVision.BuildingBlocks.Testing.Architecture;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Growth.Infrastructure.Persistence;
using TaxVision.Growth.Infrastructure.Purge;
using TaxVision.Growth.Tests.Architecture;
using Wolverine.Runtime;
using Xunit;

namespace TaxVision.Growth.Tests.Purge;

/// <summary>V2-F5-L11: reglas de la purga de Growth que no necesitan base.</summary>
public sealed class GrowthTenantPurgeTests(GrowthRoutingHostFactory factory) : IClassFixture<GrowthRoutingHostFactory>
{
    // Program siembra el programa de referidos al arrancar: base en memoria para no tocar SQL.
    private readonly WebApplicationFactory<Program> _host = factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<GrowthDbContext>>();
            services.RemoveAll<DbContextOptions<GrowthDbContext>>();
            services.AddDbContext<GrowthDbContext>(options => options.UseInMemoryDatabase("growth-purge-routing"));
        })
    );

    // Nadie olvida una tabla nueva: toda entidad del modelo se borra o se conserva con motivo.
    [Fact]
    public void Every_entity_is_purged_or_kept()
    {
        using var db = new GrowthDbContext(
            new DbContextOptionsBuilder<GrowthDbContext>()
                .UseSqlServer("Server=model-only;Database=model-only")
                .Options,
            new NoTenant()
        );
        var entities = db.Model.GetEntityTypes().Where(e => !e.IsOwned()).Select(e => e.ClrType).ToHashSet();

        var unclassified = entities
            .Where(t => !GrowthTenantPurge.PurgedEntities.Contains(t))
            .Where(t => !GrowthTenantPurge.KeptEntities.ContainsKey(t))
            .Select(t => t.Name);
        var withTenantKept = GrowthTenantPurge
            .KeptEntities.Keys.Where(t => db.Model.FindEntityType(t)?.FindProperty("TenantId") is not null)
            .Select(t => t.Name);

        Assert.Empty(unclassified);
        // Solo la auditoría de la oficina se conserva (decisión del dueño).
        Assert.Equal(["GrowthAuditEntry"], withTenantKept);
        Assert.Equal([TenantPurgeLegalExceptions.OfficeAuditRecords], TenantPurgeLegalExceptions.CodesFor("Growth"));
        Assert.Empty(GrowthTenantPurge.PurgedEntities.Where(t => !entities.Contains(t)).Select(t => t.Name));
    }

    [Fact]
    public async Task Platform_tenant_is_never_purged()
    {
        var participant = new RecordingParticipant();
        var request = new TenantPurgeRequestedIntegrationEvent
        {
            TenantId = PlatformTenant.Id,
            PurgedTenantId = PlatformTenant.Id,
            PurgeRunId = Guid.NewGuid(),
            Attempt = 1,
            ClosedAtUtc = DateTime.UtcNow,
            RequestedAtUtc = DateTime.UtcNow,
        };

        var ack = await TenantPurgeRequestedConsumer.Handle(
            request,
            participant,
            new NoSave(),
            TimeProvider.System,
            NullLogger<TenantPurgeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        Assert.Null(ack);
        Assert.Equal(0, participant.Calls);
    }

    [Fact]
    public void Acknowledgement_goes_to_the_fanout()
    {
        var runtime = _host.Services.GetRequiredService<IWolverineRuntime>();
        var message = RuntimeHelpers.GetUninitializedObject(typeof(TenantPurgeStepCompletedIntegrationEvent));

        var destinations = runtime
            .RoutingFor(typeof(TenantPurgeStepCompletedIntegrationEvent))
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString())
            .ToList();

        Assert.Equal(["rabbitmq://exchange/taxvision-events"], destinations);
    }

    // El borrado y el acuse van en la misma transacción del outbox, sobre el mismo DbContext.
    [Fact]
    public void Generated_handler_purges_inside_the_outbox_transaction()
    {
        var file = Assert.Single(
            Directory.GetFiles(
                PreGeneratedCodeRules.GeneratedDirectory("src/Services/Growth/TaxVision.Growth.Api"),
                "TenantPurgeRequestedIntegrationEventHandler*.cs",
                SearchOption.AllDirectories
            )
        );
        var code = File.ReadAllText(file);

        Assert.Contains("EfCoreEnvelopeTransaction", code);
        Assert.Contains("new TaxVision.Growth.Infrastructure.Purge.GrowthTenantPurge(growthDbContext)", code);
    }

    private sealed class RecordingParticipant : ITenantPurgeParticipant
    {
        public int Calls { get; private set; }
        public string Service => "Growth";

        public Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new TenantPurgeOutcome(1));
        }
    }

    private sealed class NoSave : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }
}

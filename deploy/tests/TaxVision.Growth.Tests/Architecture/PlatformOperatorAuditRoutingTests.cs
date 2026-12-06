using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TaxVision.Growth.Infrastructure.Persistence;
using Wolverine.Runtime;

namespace TaxVision.Growth.Tests.Architecture;

/// <summary>
/// V2-F2-L06: el registro de operador sale a RabbitMQ (fanout taxvision-events) para que Auth lo guarde. Sin su
/// PublishMessage, Wolverine lo descarta en silencio. Se mide sobre el runtime real.
/// </summary>
public sealed class PlatformOperatorAuditRoutingTests(GrowthRoutingHostFactory factory)
    : IClassFixture<GrowthRoutingHostFactory>
{
    // Program siembra el programa de referidos al arrancar: base en memoria para no tocar SQL.
    private readonly WebApplicationFactory<Program> _host = factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<GrowthDbContext>>();
            services.RemoveAll<DbContextOptions<GrowthDbContext>>();
            services.AddDbContext<GrowthDbContext>(options => options.UseInMemoryDatabase("growth-audit-routing"));
        })
    );

    [Fact]
    public void Operator_audit_is_routed_to_the_events_exchange()
    {
        var runtime = _host.Services.GetRequiredService<IWolverineRuntime>();
        var message = new PlatformOperatorActionRecordedIntegrationEvent
        {
            OperatorUserId = Guid.NewGuid(),
            Action = "routing.check",
            ResourceType = "Routing",
            ResourceId = "check",
            Outcome = PlatformOperatorActionOutcomes.Succeeded,
            SourceService = "Growth",
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.Contains("taxvision-events", StringComparison.OrdinalIgnoreCase));
    }
}

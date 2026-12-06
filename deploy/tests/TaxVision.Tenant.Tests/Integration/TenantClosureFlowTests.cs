using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Web.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TaxVision.Tenant.Application.Tenants.Commands;
using TaxVision.Tenant.Application.Tenants.DomainEvents;
using TaxVision.Tenant.Domain.Enums;
using TaxVision.Tenant.Domain.Events;
using TaxVision.Tenant.Tests.TestSupport;
using Wolverine;
using Wolverine.Transports.Tcp;
using DomainTenant = TaxVision.Tenant.Domain.Tenant;

namespace TaxVision.Tenant.Tests.Integration;

/// <summary>
/// V2-F9-L02 contra SQL real y el pipeline de Wolverine: cerrar una oficina desde la consola deja el estado, la
/// ventana de exportación (90 días), la purga programada (12 meses) y el historial en la misma transacción, y emite un
/// solo aviso de estado y una sola auditoría del operador por el outbox. Repetir el cierre con la versión vieja no
/// cambia nada ni emite otro aviso. (El acceso de solo exportación lo cubre ClosedTenantExportFlowTests en Auth.)
/// Base temporal propia.
/// </summary>
public sealed class TenantClosureFlowTests : IAsyncLifetime
{
    private const string Reason = "The office asked to close its account.";
    private readonly TenantTemporaryDatabase _database = new();
    private IHost? _host;

    public async Task InitializeAsync()
    {
        await _database.CreateAsync();
        try
        {
            _host = await TenantWolverineHost.StartAsync(
                _database.ConnectionString,
                (options, closedPort) =>
                {
                    options
                        .Discovery.IncludeType(typeof(CloseTenantHandler))
                        .IncludeType(typeof(TenantStatusChangedDomainEventHandler));
                    options.UseTaxVisionDomainEvents();
                    options.LocalQueue(DomainEventDispatchExtensions.DomainEventsQueue).Sequential();
                    options.PublishMessage<TenantStatusChangedIntegrationEvent>().ToPort(closedPort).UseDurableOutbox();
                    options
                        .PublishMessage<PlatformOperatorActionRecordedIntegrationEvent>()
                        .ToPort(closedPort)
                        .UseDurableOutbox();
                }
            );
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        await TenantWolverineHost.StopAsync(_host);
        await _database.DropAsync();
    }

    private IMessageBus Bus => _host!.Services.GetRequiredService<IMessageBus>();

    [Fact(Timeout = 120_000)]
    public async Task Close_schedules_export_window_and_purge_and_emits_once()
    {
        var tenant = await SeedAsync();
        var actor = OperatorStamps.OperatorId;

        var closed = await Bus.InvokeAsync<Result<PlatformTenantRetentionResponse>>(
            new CloseTenantCommand(
                tenant.Id,
                Reason,
                "owner_request",
                "TCK-9",
                actor,
                tenant.Version,
                OperatorStamps.Operator
            )
        );
        var repeated = await Bus.InvokeAsync<Result<PlatformTenantRetentionResponse>>(
            new CloseTenantCommand(
                tenant.Id,
                Reason,
                "owner_request",
                "TCK-9",
                actor,
                tenant.Version,
                OperatorStamps.Operator
            )
        );

        Assert.True(closed.IsSuccess, closed.IsFailure ? closed.Error.Message : null);
        Assert.True(repeated.IsFailure);

        await using var db = _database.NewContext();
        var stored = await db.Tenants.SingleAsync(t => t.Id == tenant.Id);
        Assert.Equal(EnumTenantStatus.TenantStatus.Closed, stored.Status);
        Assert.NotNull(stored.ClosedAtUtc);
        Assert.Equal(stored.ClosedAtUtc!.Value.AddDays(90), stored.ExportWindowEndsAtUtc);
        Assert.Equal(stored.ClosedAtUtc!.Value.AddMonths(12), stored.PurgeScheduledAtUtc);
        var history = await db.TenantStatusChanges.Where(c => c.TenantId == tenant.Id).ToListAsync();
        Assert.Equal(actor, Assert.Single(history).ChangedByUserId);

        await AssertSingleOutgoingAsync(nameof(TenantStatusChangedIntegrationEvent));
        // El registro viaja con su identidad de contrato, no con el nombre de la clase.
        await AssertSingleOutgoingAsync("platform.operator_action.recorded");
    }

    private async Task AssertSingleOutgoingAsync(string messageType)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && await OutgoingAsync(messageType) == 0)
            await Task.Delay(200);

        // Un momento más: un segundo aviso aparecería aquí.
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.Equal(1, await OutgoingAsync(messageType));
    }

    private Task<int> OutgoingAsync(string messageType) =>
        _database.CountEnvelopesAsync("wolverine_outgoing_envelopes", messageType);

    private async Task<DomainTenant> SeedAsync()
    {
        var tenant = DomainTenant
            .Create("Closure Tax", $"ct-{Guid.NewGuid():N}"[..20], "Etc/UTC", DateTime.UtcNow.AddYears(-1))
            .Value;
        await using var db = _database.NewContext();
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync();
        return tenant;
    }
}

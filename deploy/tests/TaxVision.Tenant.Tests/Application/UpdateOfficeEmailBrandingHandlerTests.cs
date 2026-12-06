using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Tenant.Api.Controllers;
using TaxVision.Tenant.Application.Brands.Abstractions;
using TaxVision.Tenant.Application.Brands.Commands;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Domain.Brands;
using TaxVision.Tenant.Tests.TestSupport;

namespace TaxVision.Tenant.Tests.Application;

/// <summary>
/// SCR-PB: guardar la marca de correo guarda primero y después publica el estado completo (outbox), solo para la
/// oficina del token y con concurrencia por versión.
/// </summary>
public sealed class UpdateOfficeEmailBrandingHandlerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    private static OfficeEmailBrandingDraft Draft(string signature = "The team at Acme") =>
        new("#1E466B", null, EmailHeaderStyle.LogoOnly, true, false, false, false, true, signature, "Confidential.");

    [Fact]
    public async Task Saves_then_publishes_the_full_state()
    {
        var bus = new RecordingMessageBus();
        var unitOfWork = new PublishOrderUnitOfWork(bus);
        var repository = new InMemoryEmailBrandingRepository();

        var result = await UpdateOfficeEmailBrandingHandler.Handle(
            new UpdateOfficeEmailBrandingCommand(TenantId, Actor, Draft(), ExpectedVersion: 0),
            repository,
            unitOfWork,
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal([0], unitOfWork.PublishedAtSave);
        var evt = Assert.Single(bus.Published.OfType<TenantEmailBrandingChangedIntegrationEvent>());
        Assert.Equal(TenantId, evt.TenantId);
        Assert.Equal(1, evt.Version);
        Assert.Equal("#1E466B", evt.PrimaryColor);
        Assert.Equal("LogoOnly", evt.HeaderStyle);
        Assert.True(evt.ShowPhone);
        Assert.Equal("The team at Acme", evt.SignatureLine);
        Assert.Equal("Confidential.", evt.FooterNote);
    }

    [Fact]
    public async Task Stale_version_is_a_conflict()
    {
        var repository = new InMemoryEmailBrandingRepository();
        var stored = OfficeEmailBranding.CreateDefault(TenantId);
        stored.Update(Draft("First"), Actor, DateTime.UtcNow);
        repository.Items.Add(stored);
        var bus = new RecordingMessageBus();

        var result = await UpdateOfficeEmailBrandingHandler.Handle(
            new UpdateOfficeEmailBrandingCommand(TenantId, Actor, Draft("Second"), ExpectedVersion: 0),
            repository,
            new CountingUnitOfWork(),
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.Equal("EmailBranding.VersionConflict", result.Error.Code);
        Assert.Empty(bus.Published);
    }

    // V2-F5-L04: desde la consola queda en la auditoría, sin la firma ni el pie de la oficina.
    [Fact]
    public async Task Operator_update_is_audited_without_office_texts()
    {
        var bus = new RecordingMessageBus();

        var result = await UpdateOfficeEmailBrandingHandler.Handle(
            new UpdateOfficeEmailBrandingCommand(TenantId, Actor, Draft(), 0, OperatorStamps.Operator),
            new InMemoryEmailBrandingRepository(),
            new CountingUnitOfWork(),
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(TenantOperatorAudit.EmailBrandingUpdated, audit.Action);
        Assert.Equal(TenantId, audit.TargetTenantId);
        Assert.Contains("#1E466B", audit.AfterJson);
        Assert.DoesNotContain("The team at Acme", audit.AfterJson);
        Assert.DoesNotContain("Confidential.", audit.AfterJson);
    }

    [Fact]
    public async Task Operator_reset_is_audited()
    {
        var repository = new InMemoryEmailBrandingRepository();
        var stored = OfficeEmailBranding.CreateDefault(TenantId);
        stored.Update(Draft(), Actor, DateTime.UtcNow);
        repository.Items.Add(stored);
        var bus = new RecordingMessageBus();

        var result = await ResetOfficeEmailBrandingHandler.Handle(
            new ResetOfficeEmailBrandingCommand(TenantId, Actor, OperatorStamps.Operator),
            repository,
            new CountingUnitOfWork(),
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOperatorAudit.EmailBrandingReset, OperatorStamps.SingleAudit(bus.Published).Action);
    }

    [Fact]
    public async Task Office_update_is_not_audited()
    {
        var bus = new RecordingMessageBus();

        await UpdateOfficeEmailBrandingHandler.Handle(
            new UpdateOfficeEmailBrandingCommand(TenantId, Actor, Draft(), ExpectedVersion: 0),
            new InMemoryEmailBrandingRepository(),
            new CountingUnitOfWork(),
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.Empty(bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
    }

    [Fact]
    public async Task Another_offices_id_in_the_route_is_forbidden()
    {
        var controller = new OfficeEmailBrandingController(new RecordingMessageBus())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = TenantPrincipal.For(TenantId, Actor) },
            },
        };

        var result = await controller.Get(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
    }

    private sealed class InMemoryEmailBrandingRepository : IOfficeEmailBrandingRepository
    {
        public List<OfficeEmailBranding> Items { get; } = [];

        public Task<OfficeEmailBranding?> GetAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult(Items.Find(b => b.TenantId == tenantId));

        public Task AddAsync(OfficeEmailBranding branding, CancellationToken ct)
        {
            Items.Add(branding);
            return Task.CompletedTask;
        }
    }
}

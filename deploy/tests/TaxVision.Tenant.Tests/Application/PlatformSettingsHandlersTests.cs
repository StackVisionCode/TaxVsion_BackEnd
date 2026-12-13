using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Application.Platform.Abstractions;
using TaxVision.Tenant.Application.Platform.Commands;
using TaxVision.Tenant.Application.Platform.Queries;
using TaxVision.Tenant.Domain.Platform;
using TaxVision.Tenant.Tests.TestSupport;

namespace TaxVision.Tenant.Tests.Application;

public sealed class PlatformSettingsHandlersTests
{
    private static InitializePlatformSettingsCommand Seed() =>
        new("TaxOffix", "TaxOffix LLC", "taxoffix.io", "api.taxoffix.io", "support@taxoffix.io", "billing@taxoffix.io");

    private static UpdatePlatformSettingsCommand Update(string baseDomain = "taxoffix.io", string brand = "TaxOffix") =>
        new(
            Guid.NewGuid(),
            brand,
            "TaxOffix LLC",
            baseDomain,
            $"api.{baseDomain}",
            $"support@{baseDomain}",
            $"billing@{baseDomain}"
        );

    [Fact]
    public async Task Initialize_creates_the_row_and_publishes_the_first_version()
    {
        var repo = new InMemoryPlatformSettingsRepository();
        var bus = new RecordingMessageBus();
        var uow = new CountingUnitOfWork();

        var result = await InitializePlatformSettingsHandler.Handle(
            Seed(),
            repo,
            uow,
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.Value);
        Assert.NotNull(repo.Current);
        Assert.Equal(1, uow.SaveChangesCallCount);
        var evt = Assert.IsType<PlatformSettingsChangedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal(1, evt.Version);
        Assert.Equal("taxoffix.io", evt.BaseDomain);
        Assert.Equal(PlatformTenant.Id, evt.TenantId);
    }

    [Fact]
    public async Task Initialize_never_overwrites_an_existing_row()
    {
        var repo = new InMemoryPlatformSettingsRepository();
        var bus = new RecordingMessageBus();
        await InitializePlatformSettingsHandler.Handle(
            Seed(),
            repo,
            new CountingUnitOfWork(),
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );
        repo.Current!.Update(
            "Changed By Api",
            "TaxOffix LLC",
            "taxoffix.io",
            "api.taxoffix.io",
            "support@taxoffix.io",
            "billing@taxoffix.io",
            Guid.NewGuid(),
            DateTime.UtcNow
        );
        bus.Published.Clear();

        var result = await InitializePlatformSettingsHandler.Handle(
            Seed(),
            repo,
            new CountingUnitOfWork(),
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.False(result.Value);
        Assert.Equal("Changed By Api", repo.Current.BrandName);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task Update_publishes_the_full_snapshot_with_the_new_version()
    {
        var repo = InMemoryPlatformSettingsRepository.WithSeed();
        var bus = new RecordingMessageBus();
        var uow = new CountingUnitOfWork();

        var result = await UpdatePlatformSettingsHandler.Handle(
            Update("taxoffix.com", "TaxOffix Pro"),
            repo,
            uow,
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Version);
        Assert.Equal("app.taxoffix.com", result.Value.AppHost);
        Assert.Equal(1, uow.SaveChangesCallCount);
        var evt = Assert.IsType<PlatformSettingsChangedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal(2, evt.Version);
        Assert.Equal("TaxOffix Pro", evt.BrandName);
        Assert.Equal("api.taxoffix.com", evt.ApiHost);
        Assert.Equal("test-correlation-id", evt.CorrelationId);
    }

    [Fact]
    public async Task Update_with_contact_publishes_it_and_returns_it()
    {
        var repo = InMemoryPlatformSettingsRepository.WithSeed();
        var bus = new RecordingMessageBus();
        var command = Update() with
        {
            Contact = PlatformContact
                .Create(
                    "info@taxoffix.io",
                    "7282150020",
                    "7901 4th St N",
                    "Suite 300",
                    "St. Petersburg",
                    "FL",
                    "33702",
                    "US"
                )
                .Value,
        };

        var result = await UpdatePlatformSettingsHandler.Handle(
            command,
            repo,
            new CountingUnitOfWork(),
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("(728) 215-0020", result.Value.PhoneDisplay);
        Assert.Equal("7901 4th St N, Suite 300, St. Petersburg, FL 33702, US", result.Value.Address!.SingleLine);
        var evt = Assert.IsType<PlatformSettingsChangedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal("info@taxoffix.io", evt.ContactEmail);
        Assert.Equal("+17282150020", evt.Phone);
        Assert.Equal("Suite 300", evt.AddressLine2);
        Assert.Equal("33702", evt.PostalCode);
    }

    // V2-F2-L04: el cambio de ajustes de plataforma queda en la auditoría con antes y después.
    [Fact]
    public async Task Update_records_operator_audit()
    {
        var bus = new RecordingMessageBus();

        await UpdatePlatformSettingsHandler.Handle(
            Update("taxoffix.com", "TaxOffix Pro") with
            {
                Operator = OperatorStamps.Operator,
            },
            InMemoryPlatformSettingsRepository.WithSeed(),
            new CountingUnitOfWork(),
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(TenantOperatorAudit.SettingsUpdated, audit.Action);
        Assert.Contains("\"brandName\":\"TaxOffix\"", audit.BeforeJson);
        Assert.Contains("\"brandName\":\"TaxOffix Pro\"", audit.AfterJson);
    }

    // D-77: el agente DMCA se guarda con el mismo comando, queda en la auditoría y sale en la respuesta.
    [Fact]
    public async Task Update_with_a_dmca_agent_returns_it_and_records_it_in_the_audit()
    {
        var bus = new RecordingMessageBus();
        var command = Update() with
        {
            Operator = OperatorStamps.Operator,
            DmcaAgent = PlatformDmcaAgent
                .Create("Jane Doe", "7901 4th St N, FL 33702", "copyright@taxoffix.io", null)
                .Value,
        };

        var result = await UpdatePlatformSettingsHandler.Handle(
            command,
            InMemoryPlatformSettingsRepository.WithSeed(),
            new CountingUnitOfWork(),
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(
            new PlatformDmcaAgentResponse("Jane Doe", "7901 4th St N, FL 33702", "copyright@taxoffix.io", null),
            result.Value.DmcaAgent
        );
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Contains("\"email\":\"copyright@taxoffix.io\"", audit.AfterJson);
    }

    // D-77: el endpoint público solo expone el agente cuando están el nombre, la dirección y el correo.
    [Theory]
    [InlineData("Jane Doe", "7901 4th St N", "copyright@taxoffix.io", true)]
    [InlineData("Jane Doe", null, "copyright@taxoffix.io", false)]
    [InlineData(null, "7901 4th St N", "copyright@taxoffix.io", false)]
    [InlineData("Jane Doe", "7901 4th St N", null, false)]
    public async Task Public_settings_expose_the_dmca_agent_only_when_complete(
        string? name,
        string? address,
        string? email,
        bool exposed
    )
    {
        var repo = InMemoryPlatformSettingsRepository.WithSeed();
        repo.Current!.Update(
            "TaxOffix",
            "TaxOffix LLC",
            "taxoffix.io",
            "api.taxoffix.io",
            "support@taxoffix.io",
            "billing@taxoffix.io",
            Guid.NewGuid(),
            DateTime.UtcNow,
            dmcaAgent: PlatformDmcaAgent.Create(name, address, email, "+1 728 215 0020").Value
        );

        var settings = await GetPlatformSettingsHandler.Handle(
            new GetPlatformSettingsQuery(),
            repo,
            CancellationToken.None
        );
        var published = settings.Value.ForPublic();

        Assert.NotNull(settings.Value.DmcaAgent);
        Assert.Equal(exposed, published.DmcaAgent is not null);
        if (exposed)
            Assert.Equal("+1 728 215 0020", published.DmcaAgent!.Phone);
    }

    [Fact]
    public async Task Public_settings_without_a_dmca_agent_send_null()
    {
        var settings = await GetPlatformSettingsHandler.Handle(
            new GetPlatformSettingsQuery(),
            InMemoryPlatformSettingsRepository.WithSeed(),
            CancellationToken.None
        );

        Assert.Null(settings.Value.DmcaAgent);
        Assert.Null(settings.Value.ForPublic().DmcaAgent);
    }

    [Fact]
    public async Task Update_with_identical_values_neither_saves_nor_publishes()
    {
        var repo = InMemoryPlatformSettingsRepository.WithSeed();
        var bus = new RecordingMessageBus();
        var uow = new CountingUnitOfWork();

        var result = await UpdatePlatformSettingsHandler.Handle(
            Update(),
            repo,
            uow,
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Version);
        Assert.Equal(0, uow.SaveChangesCallCount);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task Update_with_an_invalid_domain_fails_without_publishing()
    {
        var repo = InMemoryPlatformSettingsRepository.WithSeed();
        var bus = new RecordingMessageBus();

        var result = await UpdatePlatformSettingsHandler.Handle(
            Update("https://taxoffix.io"),
            repo,
            new CountingUnitOfWork(),
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("PlatformSettings.BaseDomain", result.Error.Code);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task Update_and_get_before_seeding_are_not_found()
    {
        var repo = new InMemoryPlatformSettingsRepository();

        var update = await UpdatePlatformSettingsHandler.Handle(
            Update(),
            repo,
            new CountingUnitOfWork(),
            new RecordingMessageBus(),
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );
        var get = await GetPlatformSettingsHandler.Handle(new GetPlatformSettingsQuery(), repo, CancellationToken.None);

        Assert.Equal("PlatformSettings.NotFound", update.Error.Code);
        Assert.Equal("PlatformSettings.NotFound", get.Error.Code);
    }

    // V2-F8-L13: el PUT de marca no mueve el dominio; eso va por su endpoint con permiso propio.
    [Fact]
    public async Task Update_from_the_branding_endpoint_rejects_a_domain_change()
    {
        var bus = new RecordingMessageBus();
        var uow = new CountingUnitOfWork();

        var result = await UpdatePlatformSettingsHandler.Handle(
            Update("taxoffix.com") with
            {
                DomainChangeAllowed = false,
            },
            InMemoryPlatformSettingsRepository.WithSeed(),
            uow,
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.Equal("PlatformSettings.DomainChangeRequiresDedicatedEndpoint", result.Error.Code);
        Assert.Equal(0, uow.SaveChangesCallCount);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task Update_from_the_branding_endpoint_still_changes_the_brand()
    {
        var result = await UpdatePlatformSettingsHandler.Handle(
            Update(brand: "TaxOffix Pro") with
            {
                DomainChangeAllowed = false,
            },
            InMemoryPlatformSettingsRepository.WithSeed(),
            new CountingUnitOfWork(),
            new RecordingMessageBus(),
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(("TaxOffix Pro", 2L), (result.Value.BrandName, result.Value.Version));
    }

    [Fact]
    public async Task Change_domain_requires_a_reason()
    {
        var bus = new RecordingMessageBus();

        var result = await ChangePlatformDomainHandler.Handle(
            new ChangePlatformDomainCommand(Guid.NewGuid(), "taxoffix.com", "api.taxoffix.com", "short"),
            InMemoryPlatformSettingsRepository.WithSeed(),
            new CountingUnitOfWork(),
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task Change_domain_keeps_the_brand_publishes_and_records_audit()
    {
        var repo = InMemoryPlatformSettingsRepository.WithSeed();
        var bus = new RecordingMessageBus();
        var uow = new CountingUnitOfWork();

        var result = await ChangePlatformDomainHandler.Handle(
            new ChangePlatformDomainCommand(
                Guid.NewGuid(),
                "TaxOffix.com.",
                "api.taxoffix.com",
                "DNS and certificates are ready for the new domain",
                OperatorStamps.Operator
            ),
            repo,
            uow,
            bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(
            ("taxoffix.com", "api.taxoffix.com", "TaxOffix"),
            (repo.Current!.BaseDomain, repo.Current.ApiHost, repo.Current.BrandName)
        );
        Assert.Equal(1, uow.SaveChangesCallCount);
        Assert.Single(bus.Published.OfType<PlatformSettingsChangedIntegrationEvent>());
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(TenantOperatorAudit.DomainChanged, audit.Action);
        Assert.Equal("DNS and certificates are ready for the new domain", audit.Reason);
        Assert.Contains("\"baseDomain\":\"taxoffix.io\"", audit.BeforeJson);
        Assert.Contains("\"baseDomain\":\"taxoffix.com\"", audit.AfterJson);
    }

    private sealed class InMemoryPlatformSettingsRepository : IPlatformSettingsRepository
    {
        public PlatformSettings? Current { get; private set; }

        public static InMemoryPlatformSettingsRepository WithSeed()
        {
            var repo = new InMemoryPlatformSettingsRepository();
            repo.Current = PlatformSettings
                .Create(
                    "TaxOffix",
                    "TaxOffix LLC",
                    "taxoffix.io",
                    "api.taxoffix.io",
                    "support@taxoffix.io",
                    "billing@taxoffix.io",
                    DateTime.UtcNow
                )
                .Value;
            return repo;
        }

        public Task<PlatformSettings?> GetAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public Task AddAsync(PlatformSettings settings, CancellationToken ct = default)
        {
            Current = settings;
            return Task.CompletedTask;
        }
    }
}

using BuildingBlocks.Common;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Documents.Application.Abstractions;
using TaxVision.Documents.Application.Projections;
using TaxVision.Documents.Domain.Offices;
using Xunit;

namespace TaxVision.Documents.Tests.Unit;

/// <summary>
/// PRC-03: Documents guarda el idioma de cada oficina desde el perfil de Tenant, para elegir el del recibo.
/// Ordenado por versión e idempotente; sin dato o con un idioma que no hay, inglés.
/// </summary>
public sealed class OfficeLanguageProjectionConsumerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task The_first_profile_projects_the_office_language()
    {
        var store = new Store();

        await HandleAsync(Profile(1, "es"), store);

        Assert.Equal("es", Assert.Single(store.Rows).Language);
        Assert.Equal(1, store.Saves);
    }

    [Fact]
    public async Task The_same_profile_twice_changes_nothing()
    {
        var store = new Store();

        await HandleAsync(Profile(2, "es"), store);
        await HandleAsync(Profile(2, "es"), store);

        Assert.Single(store.Rows);
        Assert.Equal(1, store.Saves);
    }

    [Fact]
    public async Task An_older_profile_is_ignored()
    {
        var store = new Store();

        await HandleAsync(Profile(3, "es"), store);
        await HandleAsync(Profile(2, "en"), store);

        Assert.Equal(("es", 3L), (store.Rows[0].Language, store.Rows[0].ProfileVersion));
    }

    [Fact]
    public async Task A_newer_profile_changes_the_language()
    {
        var store = new Store();

        await HandleAsync(Profile(1, "es"), store);
        await HandleAsync(Profile(2, null), store);

        Assert.Equal("en", store.Rows[0].Language);
        Assert.Equal(2, store.Saves);
    }

    [Theory]
    [InlineData("es-US", "es")]
    [InlineData("ES", "es")]
    [InlineData("fr", "en")]
    [InlineData(null, "en")]
    public async Task Only_english_and_spanish_are_projected(string? sent, string projected)
    {
        var store = new Store();

        await HandleAsync(Profile(1, sent), store);

        Assert.Equal(projected, store.Rows[0].Language);
    }

    [Fact]
    public async Task A_profile_without_its_tenant_is_ignored()
    {
        var store = new Store();

        await HandleAsync(Profile(1, "es") with { ProfileTenantId = Guid.Empty }, store);

        Assert.Empty(store.Rows);
    }

    // El tenant del sobre y el del perfil tienen que coincidir.
    [Fact]
    public async Task A_profile_for_another_tenant_is_ignored()
    {
        var store = new Store();

        await HandleAsync(Profile(1, "es") with { TenantId = Guid.NewGuid() }, store);

        Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task The_correlation_of_the_event_is_pushed_first()
    {
        var store = new Store();
        var correlation = new Correlation();

        await HandleAsync(Profile(1, "es") with { CorrelationId = "corr-profile" }, store, correlation);

        Assert.Equal(["corr-profile"], correlation.Pushed);
    }

    private static Task HandleAsync(
        TenantProfileChangedIntegrationEvent evt,
        Store store,
        Correlation? correlation = null
    ) =>
        OfficeLanguageProjectionConsumer.Handle(
            evt,
            store,
            store,
            correlation ?? new Correlation(),
            TimeProvider.System,
            NullLogger<OfficeLanguageRef>.Instance,
            CancellationToken.None
        );

    private static TenantProfileChangedIntegrationEvent Profile(long version, string? language) =>
        new()
        {
            EventId = Guid.NewGuid(),
            TenantId = TenantId,
            ProfileTenantId = TenantId,
            Version = version,
            UpdatedAtUtc = DateTime.UtcNow,
            DefaultLanguage = language,
        };

    private sealed class Store : IOfficeLanguageRefRepository, IUnitOfWork
    {
        public List<OfficeLanguageRef> Rows { get; } = [];
        public int Saves { get; private set; }

        public Task<OfficeLanguageRef?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(Rows.FirstOrDefault(row => row.TenantId == tenantId));

        public Task AddAsync(OfficeLanguageRef language, CancellationToken ct = default)
        {
            Rows.Add(language);
            return Task.CompletedTask;
        }

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            Saves++;
            return Task.FromResult(1);
        }
    }

    private sealed class Correlation : ICorrelationContext
    {
        public List<string> Pushed { get; } = [];
        public string CorrelationId { get; private set; } = "ambient";

        public void Set(string correlationId) => CorrelationId = correlationId;

        public IDisposable Push(string correlationId)
        {
            Pushed.Add(correlationId);
            CorrelationId = correlationId;
            return new Pop();
        }

        private sealed class Pop : IDisposable
        {
            public void Dispose() { }
        }
    }
}

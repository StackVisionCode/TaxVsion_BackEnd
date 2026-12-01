using BuildingBlocks.Messaging.TenantIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Scribe.Application.Projections;
using TaxVision.Scribe.Domain.Projections;
using TaxVision.Scribe.Tests.Rendering;

namespace TaxVision.Scribe.Tests.Projections;

/// <summary>Scribe proyecta la marca de correo de Tenant (dueño del dato) por versión: estado completo, no delta.</summary>
public sealed class TenantEmailBrandingChangedConsumerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task First_event_creates_the_row()
    {
        var repository = new FakeTenantEmailBrandRefRepository();
        var unitOfWork = new FakeUnitOfWork();

        await HandleAsync(Event(1, "Acme Tax"), repository, unitOfWork);

        var row = repository.Rows[TenantId];
        Assert.Equal(1, row.Version);
        Assert.Equal("Acme Tax", row.SignatureLine);
        Assert.Equal("#1E466B", row.PrimaryColor);
        Assert.True(row.ShowPhone);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Older_or_equal_version_is_ignored(long version)
    {
        var repository = new FakeTenantEmailBrandRefRepository();
        await HandleAsync(Event(2, "Newest"), repository, new FakeUnitOfWork());

        await HandleAsync(Event(version, "Older"), repository, new FakeUnitOfWork());

        Assert.Equal("Newest", repository.Rows[TenantId].SignatureLine);
    }

    private static TenantEmailBrandingChangedIntegrationEvent Event(long version, string signature) =>
        new()
        {
            TenantId = TenantId,
            CorrelationId = "c",
            Version = version,
            UpdatedAtUtc = DateTime.UtcNow,
            PrimaryColor = "#1E466B",
            HeaderStyle = "LogoAndName",
            ShowPhone = true,
            ShowAddress = true,
            SignatureLine = signature,
        };

    private static Task HandleAsync(
        TenantEmailBrandingChangedIntegrationEvent evt,
        FakeTenantEmailBrandRefRepository repository,
        FakeUnitOfWork unitOfWork
    ) =>
        TenantEmailBrandingChangedConsumer.Handle(
            evt,
            repository,
            unitOfWork,
            new FakeCorrelationContext(),
            NullLogger<TenantEmailBrandRef>.Instance,
            CancellationToken.None
        );
}

using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Analytics.Consumers;
using TaxVision.Signature.Domain.Analytics;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Tests.Delivery;
using TaxVision.Signature.Tests.Projections;

namespace TaxVision.Signature.Tests.Application;

/// <summary>GAP-24: una solicitud vencida suma en las métricas el día de la oficina; una desconocida no suma.</summary>
public sealed class SignatureRequestExpiredAnalyticsConsumerTests
{
    /// <summary>P21: 03:00 UTC del 13 es el 12 en Chicago.</summary>
    [Fact]
    public async Task Increments_expired_on_the_office_day()
    {
        var kit = new DeliveryTestKit();
        var analytics = new InMemoryAnalytics();

        await Handle(
            new SingleRequestRepository(kit.Request),
            kit,
            analytics,
            new DateTime(2026, 11, 13, 3, 0, 0, DateTimeKind.Utc),
            "America/Chicago"
        );

        var snapshot = Assert.Single(analytics.Snapshots);
        Assert.Equal(1, snapshot.RequestsExpired);
        Assert.Equal(new DateOnly(2026, 11, 12), snapshot.Day);
    }

    [Fact]
    public async Task Unknown_request_is_ignored()
    {
        var kit = new DeliveryTestKit();
        var analytics = new InMemoryAnalytics();
        var unitOfWork = new SavingUnitOfWork();

        await SignatureRequestExpiredAnalyticsConsumer.Handle(
            Event(kit, Guid.NewGuid(), DateTime.UtcNow),
            new SingleRequestRepository(kit.Request),
            analytics,
            unitOfWork,
            new FixedCorrelation(),
            new OfficeZone("Etc/UTC"),
            CancellationToken.None
        );

        Assert.Empty(analytics.Snapshots);
    }

    private static Task Handle(
        ISignatureRequestRepository repository,
        DeliveryTestKit kit,
        InMemoryAnalytics analytics,
        DateTime expiredAtUtc,
        string zone
    ) =>
        SignatureRequestExpiredAnalyticsConsumer.Handle(
            Event(kit, kit.Request.Id, expiredAtUtc),
            repository,
            analytics,
            new SavingUnitOfWork(),
            new FixedCorrelation(),
            new OfficeZone(zone),
            CancellationToken.None
        );

    private static SignatureRequestExpiredIntegrationEvent Event(
        DeliveryTestKit kit,
        Guid requestId,
        DateTime expiredAtUtc
    ) =>
        new()
        {
            TenantId = kit.Request.TenantId,
            SignatureRequestId = requestId,
            CreatedByUserId = kit.Request.CreatedByUserId,
            ExpiredAtUtc = expiredAtUtc,
            RevocationEpoch = 1,
            PendingSignerIds = [],
            PendingSigners = [],
        };

    private sealed class OfficeZone(string zone) : IOfficeTimeZone
    {
        public Task<BuildingBlocks.TimeZones.ResolvedTimeZone> ResolveAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult(BuildingBlocks.TimeZones.ResolvedTimeZone.Resolve(zone));
    }

    private sealed class InMemoryAnalytics : ISignatureAnalyticsRepository
    {
        public List<SignatureAnalyticsSnapshot> Snapshots { get; } = [];

        public Task<SignatureAnalyticsSnapshot> GetOrCreateForDayAsync(
            Guid tenantId,
            DateOnly day,
            SignatureCategory category,
            CancellationToken ct = default
        )
        {
            var snapshot = Snapshots.SingleOrDefault(item =>
                item.TenantId == tenantId && item.Day == day && item.Category == category
            );
            if (snapshot is null)
            {
                snapshot = SignatureAnalyticsSnapshot.CreateEmpty(tenantId, day, category);
                Snapshots.Add(snapshot);
            }
            return Task.FromResult(snapshot);
        }

        public Task<bool> TryMarkSealedAsync(Guid tenantId, Guid signatureRequestId, CancellationToken ct = default) =>
            Task.FromResult(true);
    }
}

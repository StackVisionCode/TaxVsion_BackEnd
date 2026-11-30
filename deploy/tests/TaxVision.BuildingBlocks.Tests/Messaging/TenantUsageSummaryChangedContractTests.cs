using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Wolverine.Attributes;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Messaging;

/// <summary>Resumen de uso: nombre de cable propio, solo contadores y fechas (sin datos personales).</summary>
public sealed class TenantUsageSummaryChangedContractTests
{
    [Fact]
    public void Travels_with_its_own_wire_name()
    {
        var identity = (MessageIdentityAttribute)
            Attribute.GetCustomAttribute(
                typeof(TenantUsageSummaryChangedIntegrationEvent),
                typeof(MessageIdentityAttribute)
            )!;

        Assert.Equal("subscription.usage_summary_changed.v1", identity.Alias);
    }

    [Fact]
    public void Carries_only_counters_and_dates()
    {
        var properties = typeof(TenantUsageSummaryChangedIntegrationEvent)
            .GetProperties()
            .Select(p => p.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            [
                "CorrelationId",
                "EventId",
                "Key",
                "MeasuredAtUtc",
                "OccurredOn",
                "PeriodEndUtc",
                "PeriodKey",
                "PeriodStartUtc",
                "Reserved",
                "Sequence",
                "TenantId",
                "Used",
            ],
            properties
        );
    }

    [Fact]
    public void The_period_end_is_optional_for_capacity_keys()
    {
        var evt = new TenantUsageSummaryChangedIntegrationEvent
        {
            TenantId = Guid.NewGuid(),
            Key = "email.max_connected_mailboxes",
            PeriodKey = "ongoing",
            PeriodStartUtc = DateTime.UnixEpoch,
            Used = 2,
            Reserved = 0,
            Sequence = 7,
            MeasuredAtUtc = DateTime.UtcNow,
        };

        Assert.Null(evt.PeriodEndUtc);
    }
}

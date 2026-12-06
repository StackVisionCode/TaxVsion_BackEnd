using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using Xunit;

namespace TaxVision.FinancialInsights.Tests.TestDoubles;

/// <summary>Sello de un operador de plataforma para las pruebas de auditoría (V2-F2-L05).</summary>
internal static class OperatorStamps
{
    public static readonly Guid OperatorId = Guid.Parse("8b2e3f40-5c6d-4e7f-9a01-b2c3d4e5f6a8");

    public static PlatformOperatorStamp Operator { get; } = new(OperatorId, "203.0.113.7", "trace-ops");

    /// <summary>El único registro de auditoría publicado.</summary>
    public static PlatformOperatorActionRecordedIntegrationEvent SingleAudit(IEnumerable<object> published) =>
        Assert.Single(published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());

    public static void NoAudit(IEnumerable<object> published) =>
        Assert.Empty(published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
}

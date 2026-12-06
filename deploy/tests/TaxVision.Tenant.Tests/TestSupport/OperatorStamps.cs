using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Tenant.Tests.TestSupport;

/// <summary>Sello de un operador de plataforma para las pruebas de auditoría (V2-F2-L04).</summary>
internal static class OperatorStamps
{
    public static readonly Guid OperatorId = Guid.Parse("5e3c9f0a-1b2d-4c6e-8f70-a1b2c3d4e5f6");

    public static PlatformOperatorStamp Operator { get; } = new(OperatorId, "203.0.113.7", "trace-ops");

    /// <summary>El único registro de auditoría publicado.</summary>
    public static PlatformOperatorActionRecordedIntegrationEvent SingleAudit(IEnumerable<object> published) =>
        Assert.Single(published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
}

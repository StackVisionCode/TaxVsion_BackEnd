using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Sello de un operador de plataforma para las pruebas de auditoría (V2-F2-L04).</summary>
internal static class AuthOperatorStamps
{
    public static readonly Guid OperatorId = Guid.Parse("7a1d2e3f-4b5c-4d6e-8f90-a1b2c3d4e5f7");

    public static PlatformOperatorStamp Operator { get; } = new(OperatorId, "203.0.113.7", "trace-ops");

    /// <summary>El único registro de auditoría publicado.</summary>
    public static PlatformOperatorActionRecordedIntegrationEvent SingleAudit(IEnumerable<object> published) =>
        Assert.Single(published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
}

namespace BuildingBlocks.Messaging.SubscriptionIntegrationEvents;

/// <summary>Modo vigente de un cupo vendible, tal como lo hace cumplir su servicio.</summary>
/// <param name="Key">Clave del registro de entitlements.</param>
/// <param name="OwnerContext">Servicio dueño.</param>
/// <param name="Mode"><c>Off</c>, <c>Measure</c> o <c>Enforce</c>.</param>
/// <param name="ChangedAtUtc">Último cambio del modo (una fecha fija si el modo no se puede cambiar).</param>
public sealed record QuotaModeAnnouncement(string Key, string OwnerContext, string Mode, DateTime ChangedAtUtc);

/// <summary>
/// Inv. 08 F3: lo que un servicio sabe del modo de sus cupos vendibles. Lo implementa cada servicio dueño y lo publica
/// al arrancar <c>BuildingBlocks.Infrastructure.Hosting.QuotaModeAnnouncer</c>.
/// </summary>
public interface IQuotaModeSource
{
    Task<IReadOnlyList<QuotaModeAnnouncement>> CurrentAsync(CancellationToken ct);
}

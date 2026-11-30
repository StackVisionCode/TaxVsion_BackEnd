using BuildingBlocks.ActorTypeAuthorization;

namespace BuildingBlocks.Web.ActorTypeAuthorization;

/// <summary>
/// Limita un endpoint a tokens emitidos para estas aplicaciones (claim <see cref="AccessApplication.ClaimName"/>). Lo
/// aplica <see cref="ApplicationAuthorizationFilter"/> según el modo del servicio. El del método gana al del controller.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class AllowApplicationsAttribute(params string[] applications) : Attribute
{
    public IReadOnlyCollection<string> Applications { get; } = applications;
}

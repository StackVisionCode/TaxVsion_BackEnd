using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Users;

public sealed record UserResponse(
    Guid Id,
    Guid TenantId,
    string Name,
    string LastName,
    string Email,
    UserActorType ActorType,
    Guid? CustomerId
)
{
    /// <summary>
    /// Inv. 05 A6: solo al aceptar una invitación de cliente, las aplicaciones del cliente donde puede entrar
    /// (<c>client_portal</c>, <c>client_mobile</c>). Null en el resto de respuestas.
    /// </summary>
    public IReadOnlyList<string>? ClientApplications { get; init; }
}

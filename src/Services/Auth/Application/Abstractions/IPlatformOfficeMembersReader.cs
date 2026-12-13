using BuildingBlocks.Common;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Un miembro del personal con su último acceso y sus roles activos.</summary>
public sealed record PlatformOfficeMemberRow(User User, DateTime? LastAccessAtUtc, IReadOnlyList<string> Roles);

/// <summary>
/// V2-F5-L05: lectura del personal y las invitaciones de una oficina para la plataforma. Sin filtro ambiental
/// (<c>IgnoreQueryFilters</c>) y siempre con el tenant explícito de la ruta; nunca clientes de portal.
/// </summary>
public interface IPlatformOfficeMembersReader
{
    Task<IReadOnlyList<PlatformOfficeMemberRow>> ListStaffAsync(Guid tenantId, int take, CancellationToken ct);

    /// <summary>Personal por id, de cualquier oficina (sin clientes de portal ni operadores).</summary>
    Task<IReadOnlyList<User>> FindStaffAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct);

    Task<PagedResult<Invitation>> ListStaffInvitationsAsync(
        Guid tenantId,
        InvitationStatus? status,
        int page,
        int size,
        CancellationToken ct
    );
}

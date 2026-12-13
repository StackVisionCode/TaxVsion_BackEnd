using BuildingBlocks.Common;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.SlotGating.Abstractions;
using TaxVision.Auth.Application.Terms.Personal;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Users.Queries;

public sealed record UserSummaryResponse(
    Guid Id,
    string Name,
    string LastName,
    string Email,
    string ActorType,
    bool IsActive,
    // Ciclo de vida: Active/Deactivated/Offboarded (viaja como string). Distingue un retiro terminal
    // de una simple suspensión, que IsActive por sí solo no puede.
    string Status,
    bool MfaEnabled,
    DateTime CreatedAtUtc,
    IReadOnlyList<string> Roles,
    // Solo tiene valor en usuarios de portal de cliente (ActorType CustomerPortal); permite al CRM
    // correlacionar un usuario del portal con el cliente de su perfil. Ver el filtro `CustomerId`.
    Guid? CustomerId,
    // Posición del user en el orden del seat slot gating y si quedó por encima del cupo efectivo.
    // Null para quien no está en el projection (CustomerPortal, usuarios inactivos). El CRM lo usa
    // para pintar la columna "Slot #" y el badge "Gated" en la pantalla Team members.
    int? SlotIndex,
    bool IsGated,
    // Foto confirmada del usuario (null = iniciales). Se sirve en /storage/avatars/{id}.
    Guid? AvatarFileId = null,
    // Cuándo se retiró (solo Offboarded): la tabla muestra "Offboarded <fecha>" en vez de "Joined".
    DateTime? RemovedAtUtc = null,
    // Dueño de la cuenta de la oficina: el CRM lo marca y no ofrece acciones de credencial sobre él.
    bool IsOwner = false,
    // F0-18: cómo está con su propio texto. Solo lo ve el administrador; null si no hay texto que pedirle.
    UserTermsSummary? Terms = null
);

/// <summary>Qué versión aceptó y cuándo. IP y equipo no salen de la auditoría.</summary>
public sealed record UserTermsSummary(bool Accepted, string? AcceptedVersion, DateTime? AcceptedAtUtc)
{
    public static UserTermsSummary? From(PersonalTermsState? state) =>
        state is null
            ? null
            : new UserTermsSummary(state.Accepted, state.Latest?.TermsVersion, state.Latest?.AcceptedAtUtc);
}

public sealed record GetUsersQuery(
    Guid TenantId,
    int Page = 1,
    int Size = 20,
    string? Search = null,
    bool? IsActive = null,
    Guid? CustomerId = null,
    /// <summary>Personal o clientes de portal. Sin valor, los dos — que es lo que nadie suele querer.</summary>
    UserAccountKind? AccountKind = null,
    bool IncludeTerms = false
);

public static class GetUsersHandler
{
    public static async Task<Result<PagedResult<UserSummaryResponse>>> Handle(
        GetUsersQuery query,
        IUserRepository users,
        IRoleRepository roles,
        ITenantSeatSlotProjectionRepository slotProjections,
        PersonalTermsReader terms,
        CancellationToken ct
    )
    {
        if (query.Page < 1 || query.Size is < 1 or > 100)
        {
            return Result.Failure<PagedResult<UserSummaryResponse>>(
                new Error("Query.Pagination", "Page must be >= 1 and size between 1 and 100.")
            );
        }

        var (items, total) = await users.GetPagedAsync(
            query.TenantId,
            query.Page,
            query.Size,
            query.Search,
            query.IsActive,
            query.CustomerId,
            query.AccountKind,
            ct
        );

        // Una lectura del projection del tenant alimenta toda la página — más barato que un GET por fila.
        var slots = (await slotProjections.GetByTenantAsync(query.TenantId, ct)).ToDictionary(row => row.UserId);

        IReadOnlyDictionary<Guid, PersonalTermsState> termsByUser = query.IncludeTerms
            ? await terms.GetManyAsync(query.TenantId, [.. items.Select(user => (user.Id, user.ActorType))], ct)
            : new Dictionary<Guid, PersonalTermsState>();

        var responses = new List<UserSummaryResponse>(items.Count);
        foreach (var user in items)
        {
            var userRoles = await roles.GetUserRolesAsync(user.Id, ct);
            // Solo los roles asignados reales (Role.Name). No se incluye user.Roles porque ahí el
            // actor_type viaja como pseudo-rol (UserActorRoles.For → "CustomerPortal") y se duplicaría
            // con el nombre del rol de sistema ("Customer Portal"); el actor_type ya va en ActorType.
            var roleNames = userRoles.Where(role => role.IsActive).Select(role => role.Name).ToList();

            var slot = slots.GetValueOrDefault(user.Id);
            responses.Add(
                new UserSummaryResponse(
                    user.Id,
                    user.Name,
                    user.LastName,
                    user.Email,
                    user.ActorType.ToString(),
                    user.IsActive,
                    user.Status.ToString(),
                    user.MfaEnabled,
                    user.CreatedAtUtc,
                    roleNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    user.CustomerId,
                    slot?.SlotIndex,
                    slot?.IsGated ?? false,
                    user.AvatarFileId,
                    user.RemovedAtUtc,
                    user.IsOwner,
                    UserTermsSummary.From(termsByUser.GetValueOrDefault(user.Id))
                )
            );
        }

        return Result.Success(new PagedResult<UserSummaryResponse>(responses, query.Page, query.Size, total));
    }
}

public sealed record GetUserByIdQuery(Guid TenantId, Guid UserId, bool IncludeTerms = false);

public static class GetUserByIdHandler
{
    public static async Task<Result<UserSummaryResponse>> Handle(
        GetUserByIdQuery query,
        IUserRepository users,
        IRoleRepository roles,
        ITenantSeatSlotProjectionRepository slotProjections,
        PersonalTermsReader terms,
        CancellationToken ct
    )
    {
        var user = await users.GetByIdAsync(query.UserId, ct);
        if (user is null || user.TenantId != query.TenantId)
        {
            return Result.Failure<UserSummaryResponse>(
                new Error("User.NotFound", "User does not exist in this tenant.")
            );
        }

        var userRoles = await roles.GetUserRolesAsync(user.Id, ct);
        // Solo roles reales (ver GetUsersHandler): user.Roles trae el actor_type como pseudo-rol y se
        // duplicaría con el rol de sistema; el actor_type ya va en ActorType.
        var roleNames = userRoles.Where(role => role.IsActive).Select(role => role.Name).ToList();

        var slot = await slotProjections.GetAsync(user.TenantId, user.Id, ct);
        var termsState = query.IncludeTerms ? await terms.GetAsync(user.TenantId, user.Id, user.ActorType, ct) : null;
        return Result.Success(
            new UserSummaryResponse(
                user.Id,
                user.Name,
                user.LastName,
                user.Email,
                user.ActorType.ToString(),
                user.IsActive,
                user.Status.ToString(),
                user.MfaEnabled,
                user.CreatedAtUtc,
                roleNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                user.CustomerId,
                slot?.SlotIndex,
                slot?.IsGated ?? false,
                user.AvatarFileId,
                user.RemovedAtUtc,
                user.IsOwner,
                UserTermsSummary.From(termsState)
            )
        );
    }
}

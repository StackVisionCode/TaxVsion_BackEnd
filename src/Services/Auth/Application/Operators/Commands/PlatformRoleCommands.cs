using System.Net;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Roles.Commands;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Operators.Commands;

public sealed record CreatePlatformRoleCommand(
    Guid RequestedByUserId,
    string Name,
    string? Description,
    IReadOnlyList<Guid> PermissionIds
);

/// <summary>Edición completa de un rol de operador; <paramref name="ExpectedVersion"/> es su PermissionsVersion leída.</summary>
public sealed record UpdatePlatformRoleCommand(
    Guid RoleId,
    Guid RequestedByUserId,
    string Name,
    string? Description,
    IReadOnlyList<Guid> PermissionIds,
    int ExpectedVersion
);

public sealed record DeactivatePlatformRoleCommand(Guid RoleId, Guid RequestedByUserId);

/// <summary>Rol de la oficina de plataforma tal como lo ve un operador.</summary>
public sealed record PlatformRoleResponse(
    Guid Id,
    string Name,
    string? Description,
    bool IsSystem,
    bool IsActive,
    string? TemplateCode,
    int PermissionsVersion,
    IReadOnlyList<string> PermissionCodes
);

/// <summary>
/// Reglas comunes de los roles de operador (V2-F1-L09): tenant fijo de plataforma, techo de plataforma (DV2-12),
/// permisos válidos para PlatformAdmin y auditoría de operador con antes y después.
/// </summary>
public static class PlatformRoleHandlers
{
    public const string CreatedAction = "operator.role.created";
    public const string UpdatedAction = "operator.role.updated";
    public const string DeactivatedAction = "operator.role.deactivated";

    public static readonly Error VersionConflict = new(
        "Role.VersionConflict",
        "The role was changed by someone else. Reload it and try again."
    );

    public static readonly Error NotFound = new("Role.NotFound", "Role does not exist.");

    public static readonly Error AdministratorOnly = new(
        "Role.AdministratorOnlyPermission",
        "Only the Platform Owner and the Platform Administrator can manage these connections."
    );

    private static readonly HashSet<Guid> AdministratorOnlyIds = PermissionCatalog
        .AdministratorOnlyCodes.Select(PermissionCatalog.IdOf)
        .ToHashSet();

    /// <summary>Lo pedido más los fijos que el rol ya tiene: editar el Administrator no se los quita.</summary>
    internal static List<Guid> KeepAdministratorOnly(IEnumerable<Guid> requested, IEnumerable<Guid> current) =>
        requested.Union(current.Where(AdministratorOnlyIds.Contains)).ToList();

    internal static Result ValidatePermissions(
        IReadOnlyList<Permission> catalog,
        IReadOnlyList<Guid> requested,
        IReadOnlyCollection<Guid> current
    )
    {
        var known = catalog.Select(permission => permission.Id).ToHashSet();
        if (!requested.All(known.Contains))
            return Result.Failure(new Error("Permission.NotFound", "One or more permissions do not exist."));

        var added = CreateRoleHandler.AddedPermissionIds(requested, current);
        var ceiling = PermissionCeiling.Validate(catalog, added, new HashSet<string>(), PlatformTenant.Id);
        if (ceiling.IsFailure)
            return ceiling;
        // El Administrator ya los trae fijos: nadie los agrega a mano, ni a otro rol.
        if (added.Any(AdministratorOnlyIds.Contains))
            return Result.Failure(AdministratorOnly);
        return ActorTypeRoleGuard.ValidatePermissionsForActorType(UserActorType.PlatformAdmin, added, catalog);
    }

    internal static Result<PlatformOperatorActionRecordedIntegrationEvent?> BuildAudit(
        PlatformAuditOptions options,
        Guid operatorUserId,
        IRequestContext request,
        ICorrelationContext correlation,
        string action,
        Role role,
        object? before,
        object? after
    ) =>
        PlatformOperatorAudit.BuildFor(
            options,
            operatorUserId,
            IPAddress.TryParse(request.IpAddress, out var ip) ? ip : null,
            "Auth",
            new PlatformOperatorAction(action, "Role", role.Id.ToString())
            {
                TargetTenantId = PlatformTenant.Id,
                CorrelationId = correlation.CorrelationId,
                Before = before,
                After = after,
            }
        );

    /// <summary>Foto sin PII del rol para la auditoría: nombre, estado y códigos.</summary>
    internal static object Snapshot(Role role, IReadOnlyList<Permission> catalog) =>
        new
        {
            name = role.Name,
            isActive = role.IsActive,
            permissions = CreateRoleHandler.ResolvePermissionCodesFor(role, catalog).Order().ToArray(),
        };

    internal static PlatformRoleResponse ToResponse(Role role, IReadOnlyList<Permission> catalog) =>
        new(
            role.Id,
            role.Name,
            role.Description,
            role.IsSystem,
            role.IsActive,
            role.TemplateCode,
            role.PermissionsVersion,
            CreateRoleHandler.ResolvePermissionCodesFor(role, catalog).Order().ToList()
        );

    internal static async Task<Role?> FindAsync(IRoleRepository roles, Guid roleId, CancellationToken ct)
    {
        var role = await roles.GetByIdAsync(roleId, ct);
        return role is not null && role.TenantId == PlatformTenant.Id ? role : null;
    }

    internal static AuthAuditLog RoleAudit(
        Guid operatorUserId,
        string action,
        Role role,
        IRequestContext request,
        ICorrelationContext correlation
    ) =>
        AuthAuditLog.Record(
            PlatformTenant.Id,
            operatorUserId,
            action,
            true,
            request.IpAddress,
            request.UserAgent,
            correlation.CorrelationId,
            targetType: "Role",
            targetId: role.Id
        );

    internal static RolePermissionsChangedIntegrationEvent RoleChanged(
        Role role,
        IReadOnlyList<Permission> catalog,
        ICorrelationContext correlation
    ) =>
        new()
        {
            TenantId = PlatformTenant.Id,
            RoleId = role.Id,
            RoleName = role.Name,
            PermissionCodes = CreateRoleHandler.ResolvePermissionCodesFor(role, catalog),
            PermissionsVersion = role.PermissionsVersion,
            CorrelationId = correlation.CorrelationId,
        };
}

public static class CreatePlatformRoleHandler
{
    public static async Task<Result<PlatformRoleResponse>> Handle(
        CreatePlatformRoleCommand command,
        IRoleRepository roles,
        IPlatformOwners owners,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<PlatformAuditOptions> auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (await roles.NameExistsAsync(PlatformTenant.Id, command.Name?.Trim() ?? string.Empty, ct))
            return Result.Failure<PlatformRoleResponse>(
                new Error("Role.NameConflict", "A role with this name already exists.")
            );

        var created = Role.Create(
            PlatformTenant.Id,
            command.Name!,
            command.Description,
            targetActorType: UserActorType.PlatformAdmin
        );
        if (created.IsFailure)
            return Result.Failure<PlatformRoleResponse>(created.Error);
        var role = created.Value;

        var catalog = await roles.GetPermissionsCatalogAsync(ct);
        var requested = command.PermissionIds?.Distinct().ToList() ?? [];
        var validation = PlatformRoleHandlers.ValidatePermissions(catalog, requested, []);
        if (validation.IsFailure)
            return Result.Failure<PlatformRoleResponse>(validation.Error);
        var withinCaller = await PlatformGrantCeiling.EnsureWithinCallerAsync(
            command.RequestedByUserId,
            PlatformGrantCeiling.CodesOf(requested, catalog),
            roles,
            owners,
            ct
        );
        if (withinCaller.IsFailure)
            return Result.Failure<PlatformRoleResponse>(withinCaller.Error);

        role.SetPermissions(requested);
        var operatorAudit = PlatformRoleHandlers.BuildAudit(
            auditOptions.Value,
            command.RequestedByUserId,
            request,
            correlation,
            PlatformRoleHandlers.CreatedAction,
            role,
            null,
            PlatformRoleHandlers.Snapshot(role, catalog)
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<PlatformRoleResponse>(operatorAudit.Error);

        await roles.AddAsync(role, ct);
        await audit.AddAsync(
            PlatformRoleHandlers.RoleAudit(
                command.RequestedByUserId,
                AuthAuditAction.RoleCreated,
                role,
                request,
                correlation
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);

        await bus.PublishAsync(PlatformRoleHandlers.RoleChanged(role, catalog, correlation));
        if (operatorAudit.Value is { } record)
            await bus.PublishAsync(record);
        return Result.Success(PlatformRoleHandlers.ToResponse(role, catalog));
    }
}

/// <summary>Nombre, descripción y permisos en una sola transacción; si cambian los permisos, aviso a cada titular.</summary>
public static class UpdatePlatformRoleHandler
{
    public static async Task<Result> Handle(
        UpdatePlatformRoleCommand command,
        IRoleRepository roles,
        IUserRepository users,
        IPlatformOwners owners,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<PlatformAuditOptions> auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var role = await PlatformRoleHandlers.FindAsync(roles, command.RoleId, ct);
        if (role is null)
            return Result.Failure(PlatformRoleHandlers.NotFound);
        // El Owner es rol de sistema: Update/SetPermissions lo rechazan con Role.System.
        if (role.IsSystem)
            return Result.Failure(new Error("Role.System", "System roles cannot be modified."));
        if (role.PermissionsVersion != command.ExpectedVersion)
            return Result.Failure(PlatformRoleHandlers.VersionConflict);

        var newName = command.Name?.Trim() ?? string.Empty;
        if (
            !string.Equals(newName, role.Name, StringComparison.OrdinalIgnoreCase)
            && await roles.NameExistsAsync(PlatformTenant.Id, newName, ct)
        )
            return Result.Failure(new Error("Role.NameConflict", "A role with this name already exists."));

        var catalog = await roles.GetPermissionsCatalogAsync(ct);
        var current = role.Permissions.Select(link => link.PermissionId).ToList();
        var requested = PlatformRoleHandlers.KeepAdministratorOnly(command.PermissionIds ?? [], current);
        var validation = PlatformRoleHandlers.ValidatePermissions(catalog, requested, current);
        if (validation.IsFailure)
            return validation;
        // Solo lo que se agrega cuenta contra el techo de quien edita.
        var withinCaller = await PlatformGrantCeiling.EnsureWithinCallerAsync(
            command.RequestedByUserId,
            PlatformGrantCeiling.CodesOf(CreateRoleHandler.AddedPermissionIds(requested, current), catalog),
            roles,
            owners,
            ct
        );
        if (withinCaller.IsFailure)
            return withinCaller;

        var before = PlatformRoleHandlers.Snapshot(role, catalog);
        var updated = role.Update(command.Name!, command.Description);
        if (updated.IsFailure)
            return updated;
        var permissionsChanged = !current.ToHashSet().SetEquals(requested);
        // Siempre sube la versión: así ExpectedVersion protege también los cambios de nombre.
        role.SetPermissions(requested);

        var operatorAudit = PlatformRoleHandlers.BuildAudit(
            auditOptions.Value,
            command.RequestedByUserId,
            request,
            correlation,
            PlatformRoleHandlers.UpdatedAction,
            role,
            before,
            PlatformRoleHandlers.Snapshot(role, catalog)
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        var holderNotices = permissionsChanged
            ? await RolePermissionsFanOut.PrepareForRoleHoldersAsync(
                PlatformTenant.Id,
                role.Id,
                catalog,
                users,
                roles,
                correlation.CorrelationId,
                ct
            )
            : [];

        await audit.AddAsync(
            PlatformRoleHandlers.RoleAudit(
                command.RequestedByUserId,
                AuthAuditAction.RoleUpdated,
                role,
                request,
                correlation
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);

        await bus.PublishAsync(PlatformRoleHandlers.RoleChanged(role, catalog, correlation));
        foreach (var notice in holderNotices)
            await bus.PublishAsync(notice);
        if (operatorAudit.Value is { } record)
            await bus.PublishAsync(record);
        return Result.Success();
    }
}

public static class DeactivatePlatformRoleHandler
{
    public static async Task<Result> Handle(
        DeactivatePlatformRoleCommand command,
        IRoleRepository roles,
        IUserRepository users,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<PlatformAuditOptions> auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var role = await PlatformRoleHandlers.FindAsync(roles, command.RoleId, ct);
        if (role is null)
            return Result.Failure(PlatformRoleHandlers.NotFound);

        var catalog = await roles.GetPermissionsCatalogAsync(ct);
        var before = PlatformRoleHandlers.Snapshot(role, catalog);
        var result = role.Deactivate();
        if (result.IsFailure)
            return result;

        var operatorAudit = PlatformRoleHandlers.BuildAudit(
            auditOptions.Value,
            command.RequestedByUserId,
            request,
            correlation,
            PlatformRoleHandlers.DeactivatedAction,
            role,
            before,
            PlatformRoleHandlers.Snapshot(role, catalog)
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        // Desactivar retira permisos a los titulares.
        var holderNotices = await RolePermissionsFanOut.PrepareForRoleHoldersAsync(
            PlatformTenant.Id,
            role.Id,
            catalog,
            users,
            roles,
            correlation.CorrelationId,
            ct
        );
        await audit.AddAsync(
            PlatformRoleHandlers.RoleAudit(
                command.RequestedByUserId,
                AuthAuditAction.RoleDeactivated,
                role,
                request,
                correlation
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);

        foreach (var notice in holderNotices)
            await bus.PublishAsync(notice);
        if (operatorAudit.Value is { } record)
            await bus.PublishAsync(record);
        return Result.Success();
    }
}

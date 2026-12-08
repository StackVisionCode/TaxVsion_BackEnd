using BuildingBlocks.Authorization;
using TaxVision.Notification.Application.Abstractions;

namespace TaxVision.Notification.Application.Consumers.Communication;

/// <summary>Quién puede recibir llamadas: personal con permiso y módulo, o cliente con llamadas en su portal.</summary>
internal static class CallRecipients
{
    public static async Task<bool> CanReceiveAsync(
        Guid tenantId,
        Guid userId,
        IRecipientResolver resolver,
        CancellationToken ct
    ) =>
        await HasAsync(
            tenantId,
            userId,
            CommunicationPermissions.CallStart,
            PermissionModuleMap.ModuleFor(CommunicationPermissions.CallStart),
            resolver,
            ct
        ) || await HasAsync(tenantId, userId, PortalPermissions.CallsUse, module: null, resolver, ct);

    private static async Task<bool> HasAsync(
        Guid tenantId,
        Guid userId,
        string permission,
        string? module,
        IRecipientResolver resolver,
        CancellationToken ct
    )
    {
        // Se valida solo a esta persona, sin traer a toda la oficina.
        var allowed = await resolver.ResolveAsync(
            new Participants(tenantId, [userId]),
            new RecipientValidation(RequiredCapability: permission, RequiredModule: module),
            ct
        );
        return allowed.IsSuccess && allowed.Value.Contains(userId);
    }
}

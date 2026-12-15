using System.Text.Json;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Users.Queries;

public sealed record MeTenantResponse(Guid Id, string Name, string SubDomain, string DefaultTimeZoneId);

public sealed record MePlanResponse(
    string Code,
    int MaxUsers,
    int ActiveUsers,
    int PendingInvitations,
    bool IsSuspendedForBilling,
    IReadOnlyList<string> EnabledModules
);

/// <summary>Oficina cerrada con la ventana de exportación abierta (V2-F5-L12): cierre y fin de la ventana.</summary>
public sealed record MeExportAccessResponse(DateTime ClosedAtUtc, DateTime WindowEndsAtUtc);

/// <summary>CP-09 (D-91): cliente del portal de una oficina cerrada, solo descarga hasta <c>EndsAtUtc</c>.</summary>
public sealed record MePortalDownloadAccessResponse(DateTime EndsAtUtc);

public sealed record MeResponse(
    Guid Id,
    string Name,
    string LastName,
    string Email,
    string ActorType,
    Guid? CustomerId,
    MeTenantResponse Tenant,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    string TimeZoneId,
    bool MfaEnabled,
    bool EmailVerified,
    bool PhoneVerified,
    string? PhoneNumber,
    MePlanResponse? Plan,
    // Foto confirmada (se sirve en /storage/avatars/{id}); AvatarPending = hay otra pasando el antivirus.
    Guid? AvatarFileId = null,
    bool AvatarPending = false,
    // T-20: "under_review" | "blocked" para AvatarModerationFileId (la última foto subida), o null.
    string? AvatarModerationStatus = null,
    Guid? AvatarModerationFileId = null,
    // Idioma de los avisos ("en" | "es"); null = sin preferencia.
    string? Language = null,
    // Dueño de la cuenta de la oficina.
    bool IsOwner = false,
    // Inv. 05: aplicación de la sesión actual y su estado (Allowed, Grace, NotIncluded).
    ApplicationAccessView? ApplicationAccess = null,
    // V2-F5-L12: solo con la oficina cerrada y la ventana abierta; null en una oficina activa.
    MeExportAccessResponse? ExportAccess = null,
    // Cuenta de emergencia: la consola muestra una franja fija hasta que vence.
    bool IsBreakGlass = false,
    DateTime? BreakGlassExpiresAtUtc = null,
    // CP-09 (D-91): solo para el cliente del portal de una oficina cerrada dentro de su plazo de descarga.
    MePortalDownloadAccessResponse? PortalDownloadAccess = null
);

/// <param name="Surface">Superficie del token actual (claim <c>channel</c>/<c>surface</c>), para <c>applicationAccess</c>.</param>
public sealed record GetMeQuery(Guid UserId, SessionSurface Surface = SessionSurface.Workspace);

public static class GetMeHandler
{
    public static async Task<Result<MeResponse>> Handle(
        GetMeQuery query,
        IUserRepository users,
        ITenantRegistry tenants,
        IRoleRepository roles,
        IEmergencyAccessGrantRepository grants,
        ITenantPlanLimitsStore planLimits,
        IInvitationRepository invitations,
        ApplicationAccessGate applicationAccess,
        CancellationToken ct
    )
    {
        var user = await users.GetByIdAsync(query.UserId, ct);
        if (user is null || !user.IsActive)
            return Result.Failure<MeResponse>(new Error("User.NotFound", "User does not exist."));

        var tenant = await tenants.GetByIdAsync(user.TenantId, ct);
        if (tenant is null)
            return Result.Failure<MeResponse>(new Error("Tenant.NotFound", "Tenant does not exist."));

        var (roleNames, permissions) = await UserAccessResolver.ResolveAsync(user, roles, grants, ct);

        MePlanResponse? plan = null;
        var limits = await planLimits.GetAsync(user.TenantId, ct);
        if (limits is not null)
        {
            var activeUsers = await users.CountActiveAsync(user.TenantId, ct);
            var pending = await invitations.CountPendingAsync(user.TenantId, ct);
            var modules = JsonSerializer.Deserialize<List<string>>(limits.EnabledModulesJson) ?? [];
            plan = new MePlanResponse(
                limits.PlanCode,
                limits.MaxUsers,
                activeUsers,
                pending,
                limits.IsSuspendedForBilling,
                modules
            );
        }

        return Result.Success(
            new MeResponse(
                user.Id,
                user.Name,
                user.LastName,
                user.Email,
                user.ActorType.ToString(),
                user.CustomerId,
                new MeTenantResponse(tenant.Id, tenant.Name, tenant.SubDomain, tenant.DefaultTimeZoneId),
                roleNames,
                permissions,
                UserAccessResolver.EffectiveTimeZone(user, tenant),
                user.MfaEnabled,
                user.EmailVerified,
                user.PhoneVerified,
                user.PhoneNumber,
                plan,
                user.AvatarFileId,
                user.HasLivePendingAvatar(DateTime.UtcNow),
                AvatarModerationStatusName.Of(user.AvatarModerationState),
                user.AvatarModerationFileId,
                user.Language,
                user.IsOwner,
                await applicationAccess.ViewAsync(user, query.Surface, ct),
                ExportAccessOf(tenant),
                user.IsBreakGlass,
                user.IsBreakGlass ? user.BreakGlassExpiresAtUtc : null,
                PortalDownloadAccessOf(tenant, user)
            )
        );
    }

    private static MePortalDownloadAccessResponse? PortalDownloadAccessOf(Domain.Tenants.Tenant tenant, User user) =>
        user.ActorType == UserActorType.CustomerPortal
        && tenant.IsPortalDownloadWindowOpen(DateTime.UtcNow)
        && tenant.PortalDownloadEndsAtUtc is { } endsAt
            ? new MePortalDownloadAccessResponse(endsAt)
            : null;

    private static MeExportAccessResponse? ExportAccessOf(Domain.Tenants.Tenant tenant) =>
        tenant.IsExportWindowOpen(DateTime.UtcNow)
        && tenant is { ExportWindowEndsAtUtc: { } endsAt, EffectiveExportWindowEndsAtUtc: { } effectiveEnd }
            ? new MeExportAccessResponse(endsAt.AddDays(-ClosedTenantExportWindow.Days), effectiveEnd)
            : null;
}

/// <summary>Nombre del estado de moderación de la foto tal como lo leen los fronts.</summary>
public static class AvatarModerationStatusName
{
    public const string UnderReview = "under_review";
    public const string Blocked = "blocked";

    public static string? Of(AvatarModerationState? state) =>
        state switch
        {
            AvatarModerationState.UnderReview => UnderReview,
            AvatarModerationState.Blocked => Blocked,
            _ => null,
        };
}

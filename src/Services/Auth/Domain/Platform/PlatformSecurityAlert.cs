using BuildingBlocks.Domain;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Domain.Platform;

/// <summary>SP-37: tipos de alerta de seguridad de la plataforma.</summary>
public static class SecurityAlertKind
{
    public const string FailedLoginsByAccount = "failed_logins_by_account";
    public const string FailedLoginsByIp = "failed_logins_by_ip";
    public const string AccessDeniedByUser = "access_denied_by_user";
    public const string PrivilegedRoleGranted = "privileged_role_granted";
    public const string OwnerChanged = "owner_changed";
    public const string SupportActionRequested = "support_action_requested";
    public const string SupportActionApplied = "support_action_applied";

    public static readonly IReadOnlyList<string> All =
    [
        FailedLoginsByAccount,
        FailedLoginsByIp,
        AccessDeniedByUser,
        PrivilegedRoleGranted,
        OwnerChanged,
        SupportActionRequested,
        SupportActionApplied,
    ];

    /// <summary>Las de umbral se repiten como mucho una vez por sujeto y ventana; las demás, una por hecho.</summary>
    public static bool IsThreshold(string kind) =>
        kind is FailedLoginsByAccount or FailedLoginsByIp or AccessDeniedByUser;
}

/// <summary>
/// Lo que detectó el barrido, antes de guardarse. <see cref="ReferenceId"/> es el hecho de origen (fila de auditoría o
/// pedido de soporte) en las alertas por hecho; en las de umbral va nulo.
/// </summary>
public sealed record SecurityAlertCandidate(
    string Kind,
    Guid? SubjectTenantId,
    Guid? SubjectUserId,
    string? SubjectIp,
    int Count,
    int WindowMinutes,
    Guid? ReferenceId = null,
    string? Detail = null
)
{
    /// <summary>Quién o qué disparó la alerta: la cuenta, la IP o el hecho.</summary>
    public string SubjectKey =>
        SubjectIp is not null && SubjectUserId is null ? $"ip:{SubjectIp}"
        : SubjectUserId is { } user ? $"user:{user:N}"
        : $"ref:{ReferenceId:N}";

    /// <summary>Clave única: por hecho, o por sujeto y tramo de ventana en las de umbral.</summary>
    public string DedupeKey(DateTime nowUtc)
    {
        if (!SecurityAlertKind.IsThreshold(Kind))
            return $"{Kind}:{ReferenceId:N}";

        var slice = nowUtc.Ticks / TimeSpan.FromMinutes(Math.Max(1, WindowMinutes)).Ticks;
        return $"{Kind}:{SubjectKey}:{slice}";
    }
}

/// <summary>Reglas puras de detección.</summary>
public static class SecurityAlertRules
{
    /// <summary>Roles que convierten a la cuenta en administradora o dueña.</summary>
    public static readonly IReadOnlyList<string> PrivilegedRoles = [Role.SystemTenantAdmin, Role.SystemPlatformOwner];

    /// <summary>
    /// El cambio da un rol privilegiado que antes no tenía. Sin cambio anterior registrado se alerta: no se sabe qué
    /// tenía, y es mejor un aviso de más que uno de menos.
    /// </summary>
    public static IReadOnlyList<string> GrantedPrivilegedRoles(
        IReadOnlyCollection<string> current,
        IReadOnlyCollection<string>? previous
    ) =>
        PrivilegedRoles
            .Where(role => current.Contains(role, StringComparer.Ordinal))
            .Where(role => previous is null || !previous.Contains(role, StringComparer.Ordinal))
            .ToList();
}

/// <summary>SP-37: alerta de seguridad registrada; la lista de la consola y el aviso a operadores salen de aquí.</summary>
public sealed class PlatformSecurityAlert
{
    public const int MaxDetailLength = 500;

    private PlatformSecurityAlert() { }

    public Guid Id { get; private set; }
    public string Kind { get; private set; } = default!;
    public Guid? SubjectTenantId { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Cuenta que disparó la alerta: historia.")]
    public Guid? SubjectUserId { get; private set; }

    public string? SubjectIp { get; private set; }
    public string SubjectKey { get; private set; } = default!;
    public Guid? ReferenceId { get; private set; }
    public int Count { get; private set; }
    public int WindowMinutes { get; private set; }
    public string? Detail { get; private set; }
    public string DedupeKey { get; private set; } = default!;
    public DateTime DetectedAtUtc { get; private set; }

    public static PlatformSecurityAlert Raise(SecurityAlertCandidate candidate, DateTime nowUtc) =>
        new()
        {
            Id = Guid.NewGuid(),
            Kind = candidate.Kind,
            SubjectTenantId = candidate.SubjectTenantId,
            SubjectUserId = candidate.SubjectUserId,
            SubjectIp = candidate.SubjectIp is { Length: > 45 } ip ? ip[..45] : candidate.SubjectIp,
            SubjectKey = candidate.SubjectKey,
            ReferenceId = candidate.ReferenceId,
            Count = candidate.Count,
            WindowMinutes = candidate.WindowMinutes,
            Detail = candidate.Detail is { Length: > MaxDetailLength } detail
                ? detail[..MaxDetailLength]
                : candidate.Detail,
            DedupeKey = candidate.DedupeKey(nowUtc),
            DetectedAtUtc = nowUtc,
        };
}

using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Common;

/// <summary>
/// Punto único "usuario ya autenticado → sesión": resuelve los roles efectivos y la zona horaria del
/// tenant, y emite los tokens vía <see cref="IAuthSessionIssuer"/>. Lo comparten el login directo y el
/// canje del ticket de handoff cross-dominio, para que ambos deriven las mismas reclamaciones sin
/// duplicar las reglas de resolución.
/// </summary>
public static class SessionEstablishment
{
    public static async Task<IssuedTokens> IssueAsync(
        User user,
        Tenant tenant,
        IReadOnlyCollection<string> authMethods,
        string? deviceName,
        SessionSurface surface,
        IRoleRepository roles,
        IAuthSessionIssuer issuer,
        CancellationToken ct
    )
    {
        var (roleNames, _) = await UserAccessResolver.ResolveAsync(user, roles, ct);
        var timeZone = UserAccessResolver.EffectiveTimeZone(user, tenant);
        return await issuer.StartSessionAsync(user, timeZone, roleNames, authMethods, deviceName, surface, ct);
    }

    /// <summary>
    /// Gate de SESIÓN ÚNICA. Si el usuario ya tiene alguna sesión viva (sin revocar ni vencida), NO emite: devuelve un vale
    /// de takeover para que el frontend confirme (interstitial) y luego <c>POST /auth/session/takeover</c>
    /// revoque las anteriores y cree la nueva. Sin sesiones previas, emite normal. Debe pasar por acá
    /// cada punto que iba a mintear una sesión ya autenticada (login directo, verificación MFA, canje
    /// de handoff), para que el gate sea único y no se pueda saltar por una rama.
    /// <para>
    /// <paramref name="rememberDevice"/> viaja en el vale porque el dispositivo de confianza no se puede
    /// crear sin sesión: lo cumple <c>TakeoverSessionHandler</c> al confirmar.
    /// </para>
    /// </summary>
    public static async Task<SessionOutcome> IssueOrRequireTakeoverAsync(
        User user,
        Tenant tenant,
        IReadOnlyCollection<string> authMethods,
        string? deviceName,
        bool mustEnrollMfa,
        SessionSurface surface,
        IRoleRepository roles,
        IAuthSessionIssuer issuer,
        ISessionRepository sessions,
        ISessionTakeoverTicketStore takeoverTickets,
        ISessionLifetimeGate lifetime,
        CancellationToken ct,
        bool rememberDevice = false
    )
    {
        // IgnoreQueryFilters ya aplicado en el repo (guardrail #8): el login corre pre-JWT, sin tenant
        // en contexto, y el userId propio es la clave confiable.
        // Sesión única por canal: una web y una móvil conviven; solo compite la del mismo canal.
        var active = await sessions.GetActiveSessionsByUserAsync(user.Id, ct);
        if (await AnyLiveAsync(active.Where(session => session.CompetesWith(surface)), lifetime, ct))
        {
            var ticket = await takeoverTickets.IssueAsync(
                new SessionTakeoverPayload(
                    user.TenantId,
                    user.Id,
                    [.. authMethods],
                    deviceName,
                    mustEnrollMfa,
                    surface,
                    rememberDevice
                ),
                ct
            );
            return SessionOutcome.Takeover(ticket);
        }

        var issued = await IssueAsync(user, tenant, authMethods, deviceName, surface, roles, issuer, ct);
        return SessionOutcome.Issued(issued);
    }

    // Una sesión vencida por inactividad o vida máxima sigue sin revocar hasta el barrido, pero ya no está en uso.
    private static async Task<bool> AnyLiveAsync(
        IEnumerable<UserSession> sessions,
        ISessionLifetimeGate lifetime,
        CancellationToken ct
    )
    {
        foreach (var session in sessions)
            if (await lifetime.EndReasonAsync(session, ct) is null)
                return true;
        return false;
    }
}

/// <summary>Desenlace del gate de sesión única: o se emitieron tokens, o hace falta confirmar el takeover.</summary>
public sealed record SessionOutcome
{
    private SessionOutcome() { }

    public IssuedTokens? Tokens { get; private init; }
    public Guid? TakeoverTicket { get; private init; }
    public bool TakeoverRequired => TakeoverTicket is not null;

    public static SessionOutcome Issued(IssuedTokens tokens) => new() { Tokens = tokens };

    public static SessionOutcome Takeover(Guid ticket) => new() { TakeoverTicket = ticket };
}

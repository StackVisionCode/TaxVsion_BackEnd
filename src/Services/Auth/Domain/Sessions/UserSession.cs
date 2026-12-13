using BuildingBlocks.Domain;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Sessions.Events;

namespace TaxVision.Auth.Domain.Sessions;

public sealed class UserSession : AggregateRoot
{
    private UserSession() { }

    [UserReference(
        UserReferenceKind.Credential,
        HandledBy = "OffboardUserHandler",
        Note = "Denylist y revocación al instante (SessionAccessCutoff)."
    )]
    public Guid UserId { get; private set; }
    public string? DeviceName { get; private set; }
    public string? UserAgent { get; private set; }
    public string? IpAddress { get; private set; }

    /// <summary>IP con la que se inició la sesión; <see cref="IpAddress"/> es la última vista.</summary>
    public string? StartIpAddress { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime LastSeenAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public string? RevokedReason { get; private set; }

    /// <summary>Quién la cerró desde la gestión del equipo; nulo si la cerró su dueño o el sistema.</summary>
    [UserReference(UserReferenceKind.Provenance, Note = "Auditoría: quién cerró la sesión.")]
    public Guid? RevokedByUserId { get; private set; }
    public SessionChannel Channel { get; private set; }

    /// <summary>Ubicación aproximada al iniciar la sesión; no cambia después.</summary>
    public SessionLocation? Location { get; private set; }

    public bool IsActive => RevokedAtUtc is null;

    /// <summary>F3-03 (SP-26): primera sesión desde este navegador y sistema; se avisa al dueño de la cuenta.</summary>
    public void FlagNewDevice() =>
        AddDomainEvent(new SignedInFromNewDevice(TenantId, UserId, Id, UserAgent, StartIpAddress));

    /// <summary>Una sesión nueva en esa superficie le disputa la sesión única a esta (mismo canal).</summary>
    public bool CompetesWith(SessionSurface surface) => Channel == ChannelOf(surface);

    private static SessionChannel ChannelOf(SessionSurface surface) =>
        surface.IsApp() ? SessionChannel.Mobile : SessionChannel.Web;

    /// <summary>
    /// El token repetido es del mismo navegador y dirección que lo acaba de rotar: no es un robo. Solo sesiones web.
    /// </summary>
    public bool IsHarmlessRepeat(RefreshToken token, string? ipAddress, string? userAgent, DateTime nowUtc) =>
        IsActive
        && Channel == SessionChannel.Web
        && token.WasJustRotated(nowUtc)
        && IpAddress is not null
        && IpAddress == Truncate(ipAddress, 45)
        && UserAgent is not null
        && UserAgent == Truncate(userAgent, 512);

    public static UserSession Start(
        Guid tenantId,
        Guid userId,
        string? deviceName,
        string? userAgent,
        string? ipAddress,
        SessionSurface surface = SessionSurface.Workspace,
        SessionLocation? location = null
    )
    {
        var session = new UserSession
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            DeviceName = Truncate(deviceName, 100),
            UserAgent = Truncate(userAgent, 512),
            IpAddress = Truncate(ipAddress, 45),
            StartIpAddress = Truncate(ipAddress, 45),
            CreatedAtUtc = DateTime.UtcNow,
            LastSeenAtUtc = DateTime.UtcNow,
            Channel = ChannelOf(surface),
            Location = location,
        };
        session.SetTenant(tenantId);
        return session;
    }

    public void Touch(string? ipAddress)
    {
        LastSeenAtUtc = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(ipAddress))
            IpAddress = Truncate(ipAddress, 45);
    }

    public void Revoke(string reason, Guid? revokedByUserId = null)
    {
        if (RevokedAtUtc is not null)
            return;

        RevokedAtUtc = DateTime.UtcNow;
        RevokedReason = reason;
        RevokedByUserId = revokedByUserId;
    }

    /// <summary>Anota quién pidió un cierre hecho en bloque; no cambia una sesión abierta ni un autor ya anotado.</summary>
    public void AttributeRevocationTo(Guid revokedByUserId)
    {
        if (RevokedAtUtc is not null && RevokedByUserId is null)
            RevokedByUserId = revokedByUserId;
    }

    /// <summary>D-113: redondea la ubicación de una sesión guardada antes de D-58. True si cambió.</summary>
    public bool RoundLocation() => Location?.RoundCoordinates() == true;

    private static string? Truncate(string? value, int maxLength) =>
        value is null ? null
        : value.Length <= maxLength ? value
        : value[..maxLength];
}

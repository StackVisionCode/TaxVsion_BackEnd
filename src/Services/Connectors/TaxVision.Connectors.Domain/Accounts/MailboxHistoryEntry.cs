using BuildingBlocks.Domain;
using TaxVision.Connectors.Domain.Shared;

namespace TaxVision.Connectors.Domain.Accounts;

public enum MailboxHistoryEvent
{
    Connected = 1,
    Reconnected = 2,

    /// <summary>Se autorizó de nuevo para dar permisos que faltaban.</summary>
    PermissionsUpdated = 3,

    /// <summary>El buzón dejó de funcionar y hay que reconectarlo.</summary>
    ConnectionLost = 4,
    Disconnected = 5,
}

public enum MailboxHistoryReason
{
    RequestedByOffice = 1,

    /// <summary>El dueño del buzón personal dejó la oficina.</summary>
    OwnerLeft = 2,

    /// <summary>Google o Microsoft dejaron de aceptar el permiso.</summary>
    ProviderRejected = 3,

    /// <summary>El servidor IMAP rechazó el usuario o la contraseña.</summary>
    PasswordRejected = 4,

    /// <summary>No se pudieron renovar los avisos de correo nuevo.</summary>
    NotificationsFailed = 5,
}

/// <summary>
/// Un cambio en la conexión de un buzón: cuándo, qué, por qué y quién. Solo se agrega. No lleva la dirección ni datos del
/// proveedor: la dirección está en el buzón y la consola la muestra enmascarada.
/// </summary>
public sealed class MailboxHistoryEntry : TenantEntity
{
    private MailboxHistoryEntry() { }

    public Guid AccountId { get; private set; }
    public ProviderCode Provider { get; private set; }
    public MailboxHistoryEvent Event { get; private set; }
    public MailboxHistoryReason? Reason { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Quien lo hizo; null si fue el sistema.")]
    public Guid? ActorUserId { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }

    internal static MailboxHistoryEntry Of(
        TenantEmailAccount account,
        MailboxHistoryEvent happened,
        MailboxHistoryReason? reason,
        Guid? actorUserId,
        DateTime occurredAtUtc
    )
    {
        var entry = new MailboxHistoryEntry
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            Provider = account.ProviderCode,
            Event = happened,
            Reason = reason,
            ActorUserId = actorUserId is { } userId && userId != Guid.Empty ? userId : null,
            OccurredAtUtc = DateTime.SpecifyKind(occurredAtUtc, DateTimeKind.Utc),
        };
        entry.SetTenant(account.TenantId);
        return entry;
    }

    internal static MailboxHistoryReason ReasonOf(TenantEmailAccountErrorSource source) =>
        source switch
        {
            TenantEmailAccountErrorSource.ImapCredentials => MailboxHistoryReason.PasswordRejected,
            TenantEmailAccountErrorSource.WatchRenewal => MailboxHistoryReason.NotificationsFailed,
            _ => MailboxHistoryReason.ProviderRejected,
        };
}

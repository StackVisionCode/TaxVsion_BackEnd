using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;

namespace TaxVision.Notification.Application.Common;

/// <summary>
/// Revisa si el SMS de firma salió; si no (STOP, número malo, sin saldo), el mismo aviso va por correo.
/// Lleva solo uno de los tres eventos originales.
/// </summary>
public sealed record SignatureSmsFallbackDue(
    string Phone,
    int Attempt,
    SignerInvitedIntegrationEvent? Invitation = null,
    SignatureRequestReminderDueIntegrationEvent? Reminder = null,
    SignedDocumentsDeliveryReadyIntegrationEvent? Delivery = null
)
{
    public const string InvitationKind = "sig.signer_invited.sms";
    public const string ReminderKind = "sig.request_reminder_due.sms";
    public const string DeliveryKind = "sig.signed_documents_ready.sms";
    private const string EmailChannel = "Email";

    /// <summary>La baja se sabe en segundos; las otras dos vueltas cubren un servicio de SMS lento.</summary>
    public static readonly IReadOnlyList<TimeSpan> Delays =
    [
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromHours(1),
    ];

    public bool IsLastAttempt => Attempt >= Delays.Count - 1;

    public IntegrationEvent Source =>
        (IntegrationEvent?)Invitation
        ?? (IntegrationEvent?)Reminder
        ?? Delivery
        ?? throw new InvalidOperationException("The signature SMS check carries no event.");

    public string Kind =>
        Invitation is not null ? InvitationKind
        : Reminder is not null ? ReminderKind
        : DeliveryKind;

    /// <summary>El mismo aviso por correo. La campana del portal ya salió con el SMS: la invitación no la repite.</summary>
    public object ByEmail() =>
        Invitation is not null ? Invitation with { PreferredChannel = EmailChannel, MappedCustomerId = null }
        : Reminder is not null ? Reminder with { PreferredChannel = EmailChannel }
        : Delivery! with { Signer = Delivery.Signer with { PreferredChannel = EmailChannel } };
}

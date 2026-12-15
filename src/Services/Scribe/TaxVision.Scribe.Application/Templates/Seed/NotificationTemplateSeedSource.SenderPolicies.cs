using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// Política de remitente de cada plantilla de correo sembrada (SCR-PA, matriz de remitentes). Una sola lista, en el
/// código: el layout sale de la política (<c>system-base</c> para <c>SystemOnly</c>; <c>tenant-base</c> para lo que
/// lleva la marca de la oficina). Una clave nueva sin entrada aquí no pasa <c>SenderPolicyCatalogTests</c>.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    private const string SystemLayout = "system-base";
    private const string OfficeLayout = "tenant-base";

    // Firma, documentos, formularios de externos, citas y reuniones: el sistema con la marca de la oficina.
    private static readonly HashSet<string> SystemBrandedKeys = new(StringComparer.Ordinal)
    {
        "communication.meeting.invitation",
        "communication.meeting.cancelled.v1",
        "communication.meeting.rescheduled.v1",
        "communication.meeting.reminder.v1",
        "sig.invitation.v1",
        "sig.reminder.v1",
        "sig.completed.v1",
        "sig.partial_copy.v1",
        "sig.expired.v1",
        "sig.declined.v1",
        "storage.share_invited.v1",
        "storage.share_code.v1",
        "calendar.appointment_attendee_added.v1",
        "calendar.appointment_scheduled.v1",
        "calendar.appointment_rescheduled.v1",
        "calendar.appointment_updated.v1",
        "calendar.appointment_cancelled.v1",
        "task.form_access_link.v1",
        "task.form_participant_returned.v1",
        "task.form_participant_completed.v1",
        "task.form_participant_reminder.v1",
        "task.form_participant_cancelled.v1",
        "task.form_participant_attachment_rejected.v1",
        "email.branding_test.v1",
        // CP-09 (D-91): aviso al cliente de una oficina cerrada, con la marca de su oficina.
        "auth.closed_office_portal_notice",
    };

    // Correo de la oficina a su cliente sin enlace de acceso (o con el enlace acotado de pago de la factura).
    private static readonly HashSet<string> OfficePreferredKeys = new(StringComparer.Ordinal)
    {
        "billing.invoice_sent",
        "task.waiting_on_client.v1",
        "calendar.booking_declined.v1",
        "task.client_request_created.v1",
        "task.client_request_document_rejected.v1",
        "task.form_request_assigned.v1",
        "task.form_request_returned.v1",
        "task.form_request_completed.v1",
        "task.form_attachment_rejected.v1",
        "task.form_request_reminder.v1",
    };

    // Identidad, seguridad, avisos de la plataforma a la oficina y facturación del SaaS.
    private static readonly HashSet<string> SystemOnlyKeys = new(StringComparer.Ordinal)
    {
        "auth.account-secured",
        "auth.password-change-required",
        "auth.password-changed",
        "auth.password_reset",
        "auth.password-reset.office",
        "auth.password-reset.operator",
        "auth.otp_code",
        "auth.email_change",
        "auth.security_alert",
        "auth.tenant_recovery",
        "auth.welcome",
        "auth.invitation",
        "auth.user_offboarding_incomplete.v1",
        "payments.payout_failed.v1",
        "payments.connect_account_restricted.v1",
        "payments.connect_account_onboarding_required.v1",
        "storage.file_infected.v1",
        "storage.dmca_takedown.v1",
        "storage.dmca_counter_notice.v1",
        "storage.dmca_reinstated.v1",
        "storage.legal_hold_placed.v1",
        "storage.legal_hold_lifted.v1",
        "storage.cloud_connection_review_required.v1",
        "storage.external_drive_suspended",
        "storage.external_drive_grace_ending",
        "storage.external_drive_revoked",
        "storage.almost_full",
        "storage.full",
        "storage.files_waiting",
        "storage.recordings_expiring",
        "demo.verification_code.v1",
        "demo.confirmed.v1",
        "demo.new_booking.v1",
        "demo.rescheduled.v1",
        "demo.cancelled.v1",
        "demo.already_booked.v1",
        "demo.needs_reschedule.v1",
        "demo.reminder.v1",
        "wallet.low_balance",
        "wallet.auto_recharge_succeeded",
        "wallet.auto_recharge_paused",
        "wallet.auto_recharge_daily_limit",
        "wallet.price_increase_scheduled",
        "wallet.price_increase_cancelled",
        "wallet.frozen",
        "wallet.campaign_paused",
        "seats.user_gated.v1",
        "seats.user_unlocked.v1",
        "tenant.wisp_review_due.v1",
        "tenant.security_coordinator_vacated.v1",
        "campaign.schedules_paused_on_offboarding.v1",
        "campaigns.channel_quota_reached",
        "sig.preparer_attention_required.v1",
        "sig.preparer_changed.v1",
        "sig.links_expiration_assigned.v1",
        "sig.verification-challenge.v1",
        "sig.auto_send_blocked_by_quota",
        "auth.operator_attestation_requested",
        "auth.security_incident_office_notice",
        "auth.emergency_access_office_notice",
        "auth.office_sessions_revoked_notice",
        "cloudstorage.dmca_notice_recorded",
        "customer.archived_clients_review_due",
        "platform.ops_alert",
        "platform.tenant_purge_stalled",
        "platform.office_export_requested",
        "auth.office_export_decided",
        "platform.security_alert",
        "tenant.purge_notice_due",
        "tenant.office_closed",
        "connectors.office_mailbox_review_required.v1",
        "communication.meeting.recording_ready.v1",
        "onboarding.otp_code",
        "onboarding.registration_ready",
        "onboarding.receipt_ready",
        "onboarding.payment_failed",
        "giftcards.share",
        "referral.reward.granted",
        "subscription.discount_ending",
        "subscription.suspended",
        "subscription.access_ending",
        "subscription.cancellation_scheduled",
        "subscription.version_change_scheduled",
        "subscription.price_change_scheduled",
        "subscription.billing_cycle_changed",
        "subscription.period_extended",
        "subscription.operator_plan_change_proposed",
        "subscription.office_closure_notice_due",
        "subscription.expired",
        "subscription.renewal_upcoming",
        "subscription.reactivated",
        "subscription.recurring_charge",
        "subscription.payment_receipt",
        "subscription.recurring_charge_failed",
        "subscription.billing_mode_changed",
        "subscription.mandate_created",
        "reminder.due",
        "task.form_access_code.v1",
        "task.form_request_submitted.v1",
        "task.form_action_failed.v1",
        "sig.kba_challenge.v1",
    };

    /// <summary>Política declarada de una clave; null si la lista no la nombra.</summary>
    public static SenderPolicy? DeclaredSenderPolicy(string templateKey) =>
        SystemOnlyKeys.Contains(templateKey) ? SenderPolicy.SystemOnly
        : SystemBrandedKeys.Contains(templateKey) ? SenderPolicy.SystemBranded
        : OfficePreferredKeys.Contains(templateKey) ? SenderPolicy.OfficePreferred
        : null;

    // El layout de un correo lo dice su política; push no tiene layout ni remitente.
    private static NotificationTemplateSeed WithSenderPolicy(NotificationTemplateSeed seed)
    {
        if (seed.Channel != TemplateChannel.Email || DeclaredSenderPolicy(seed.TemplateKey) is not { } policy)
            return seed;
        return seed with
        {
            SenderPolicy = policy,
            LayoutKey = policy == SenderPolicy.SystemOnly ? SystemLayout : OfficeLayout,
        };
    }
}

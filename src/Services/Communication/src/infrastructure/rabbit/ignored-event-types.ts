/**
 * Eventos del fanout `taxvision-events` que Communication recibe y descarta a propósito, sin aviso en el
 * log. Cada tipo va con el nombre con que llega: el `eventType` del cuerpo o, si no trae, el header AMQP
 * `type` (alias de `[MessageIdentity]` o nombre CLR). `NodeInteropContractTests` (.NET) lee este archivo:
 * un evento nuevo de .NET sin handler en Node ni entrada aquí pone la prueba en rojo.
 */
export const INTENTIONALLY_IGNORED_EVENT_TYPES: ReadonlySet<string> = new Set([
  // Auth — Onboarding, dominios, MFA, correos de cuenta, cupos y acuses del retiro: Notification, Billing, Subscription y Auth.
  // Communication solo sigue el ciclo del usuario (registered, roles, deactivated, reactivated, offboarded).
  'BuildingBlocks.Messaging.AuthIntegrationEvents.EmailChangeRequestedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.InvitationCreatedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.MfaChallengeRequestedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.OnboardingCancelRequestedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.OnboardingOrphanDetectedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.OnboardingOtpRequestedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.OnboardingPaymentFailedNotificationRequestedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.OnboardingProvisioningStartedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.OnboardingProvisioningStepFailedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.OnboardingReceiptReadyIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.OnboardingRefundRequestedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.OnboardingRegistrationReadyIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.PasswordResetRequestedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.SecurityAlertIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.SubscriptionActivatedForOnboardingIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.TenantCreatedForOnboardingIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.TenantDomainActivatedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.TenantDomainCreatedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.TenantDomainDisabledIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.TenantDomainProvisioningFailedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.TenantDomainReservedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.TenantDomainVerifiedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.TenantOnboardingCompletedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.TenantOwnerCreatedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.TenantRecoveryRequestedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.TenantResolutionFailedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.TenantSubscriptionEmailRequestedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.TenantTermsAcceptedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.UserSlotGatedIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.UserSlotPriorityOverriddenIntegrationEvent',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.UserSlotUnlockedIntegrationEvent',
  'auth.session.ended.v1',
  'auth.user.offboarding_step_completed.v1',
  // Modo de autorización de plataforma: Auth lo escribe en Redis y Communication lee esa clave (V2-F1-L15).
  'auth.platform_authorization_mode.changed.v1',
  // Aviso del operador (DV2-22): solo Notification lo consume.
  'auth.operator_notice.published.v1',
  'auth.operator_attestation.requested.v1',
  // Incidente de seguridad (DV2-22): solo Notification lo consume.
  'auth.security_incident.office_notice_requested.v1',
  // Concesión de emergencia (DV2-05): solo Notification la consume.
  'auth.emergency_access_grant.changed.v1',
  // Contención de incidentes (V2-F3-L03): solo Notification la consume.
  'auth.office_sessions_revoked.v1',
  // Pedido de borrado de un miembro del equipo (PB-08): lo consume Customer (bandeja de privacidad).
  'auth.staff_privacy_deletion_requested.v1',
  'BuildingBlocks.Messaging.AuthIntegrationEvents.UserOffboardingIncompleteIntegrationEvent',
  // Billing — Facturas y cobros aplicados: Notification y PaymentClient. Emitida: Tenant (actividad del equipo).
  'BuildingBlocks.Messaging.BillingIntegrationEvents.OnboardingInvoiceRequestedIntegrationEvent',
  'billing.invoice.issued',
  'billing.invoice.paid',
  'billing.invoice.payment_rejected',
  'billing.invoice.voided',
  'billing.invoice_sent.v1',
  // Calendar — Asistentes, avisos y ocurrencias: Notification y Reminder. Una ocurrencia suelta no toca la sala de
  // la serie; la sala la cancela appointment_cancelled y la mueve appointment_rescheduled.
  'BuildingBlocks.Messaging.CalendarIntegrationEvents.AppointmentAttendeeRespondedIntegrationEvent',
  // Solicitudes de reserva del portal: las atiende Notification; la sala se crea recién al aprobar.
  'calendar.booking_requested.v1',
  'calendar.booking_declined.v1',
  // Demo pública del landing: la cita no es virtual (sin sala); los correos los manda Notification.
  'calendar.public_booking_code_requested.v1',
  'calendar.public_booking_confirmed.v1',
  'calendar.public_booking_rescheduled.v1',
  'calendar.public_booking_cancelled.v1',
  'calendar.public_booking_reminder_due.v1',
  'calendar.public_booking_already_booked.v1',
  'calendar.booking_page_host.changed.v1',
  'calendar.public_booking_needs_reschedule.v1',
  'BuildingBlocks.Messaging.CalendarIntegrationEvents.AppointmentStartingSoonIntegrationEvent',
  'BuildingBlocks.Messaging.CalendarIntegrationEvents.CalendarSeriesSplitIntegrationEvent',
  'BuildingBlocks.Messaging.CalendarIntegrationEvents.OccurrenceCancelledIntegrationEvent',
  // Campaigns — Pausas por retiro: Notification. Las unidades de envío ya no pasan por el fanout (campaigns-dispatch).
  'BuildingBlocks.Messaging.CampaignsIntegrationEvents.CampaignSchedulesPausedOnOffboardingIntegrationEvent',
  // Campaigns — Aviso de cuota gratuita de Push e In-App: Notification.
  'campaigns.channel_quota_threshold_reached.v1',
  // Catalog — Ítems del catálogo: Inventory.
  'BuildingBlocks.Messaging.CatalogIntegrationEvents.CatalogItemCreatedIntegrationEvent',
  'BuildingBlocks.Messaging.CatalogIntegrationEvents.CatalogItemDeactivatedIntegrationEvent',
  'catalog.item.tracking_changed.v1',
  // ClientForms — Formularios del cliente: Customer, Signature y Notification.
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.CustomerProfileUpdateFromFormAppliedIntegrationEvent',
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.CustomerProfileUpdateFromFormRejectedIntegrationEvent',
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.SignatureRequestFromFormCreatedIntegrationEvent',
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.SignatureRequestFromFormFailedIntegrationEvent',
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.FormRequestAssignedIntegrationEvent',
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.FormRequestSubmittedIntegrationEvent',
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.FormRequestReturnedIntegrationEvent',
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.FormRequestCompletedIntegrationEvent',
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.FormRequestCancelledIntegrationEvent',
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.FormAttachmentRejectedIntegrationEvent',
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.FormRequestReminderDueIntegrationEvent',
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.FormActionFailedIntegrationEvent',
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.CustomerCreationFromFormCompletedIntegrationEvent',
  'BuildingBlocks.Messaging.ClientFormsIntegrationEvents.CustomerCreationFromFormRejectedIntegrationEvent',
  // CloudStorage — Auditoría, enlaces compartidos, cuotas, DMCA y pedidos internos: Notification y CloudStorage.
  // Communication solo sigue los archivos que adjunta (cloudstorage-consumers.ts).
  'BuildingBlocks.Messaging.CloudStorageIntegrationEvents.CloudConnectionReviewRequiredIntegrationEvent',
  'BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileAccessAuditedIntegrationEvent',
  'BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileDeletionSkippedIntegrationEvent',
  'BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ReassignFileOwnerRequestedIntegrationEvent',
  'BuildingBlocks.Messaging.CloudStorageIntegrationEvents.SaveFileRequestedIntegrationEvent',
  'BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ShareLinkAccessDeniedIntegrationEvent',
  'BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ShareLinkCreatedIntegrationEvent',
  'BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ShareLinkExternalRecipientInvitedIntegrationEvent',
  'BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ShareLinkPermissionChangedIntegrationEvent',
  'BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ShareLinkRevokedIntegrationEvent',
  'BuildingBlocks.Messaging.CloudStorageIntegrationEvents.StorageLimitExceededIntegrationEvent',
  'cloudstorage.customer_document_uploaded.v1',
  // Archivo en espera de espacio: la grabación sigue en Processing (GET del archivo = AwaitingSpace) y llega `available`.
  'cloudstorage.file_held_for_quota.v1',
  // Avisos de espacio a la oficina: los atiende Notification.
  'cloudstorage.storage_usage_level_reached.v1',
  'cloudstorage.held_files_waiting.v1',
  'cloudstorage.held_files_saved.v1',
  'cloudstorage.held_recordings_expiring.v1',
  'cloudstorage.storage_reservation_confirmed.v1',
  'cloudstorage.storage_reservation_released.v1',
  'cloudstorage.file_source_declared.v1',
  'BuildingBlocks.Messaging.CloudStorageIntegrationEvents.DmcaCounterNoticeSubmittedIntegrationEvent',
  'cloudstorage.file.restored.v1',
  'cloudstorage.sharelink.accessed.v1',
  'cloudstorage.sharelink.expired.v1',
  // Avisos de External Drive (suspendido, por revocar, revocado): Notification.
  'cloudstorage.connection_state_changed.v1',
  // Aviso a la oficina por la vista previa de moderación (V2-F2-L08): Notification.
  'cloudstorage.moderation_preview.accessed.v1',
  // Aviso DMCA a la oficina del archivo (V2-F8-L10): Notification.
  'cloudstorage.dmca_notice_recorded.v1',
  // Connectors — Buzones y correo entrante: Correspondence y Notification.
  'BuildingBlocks.Messaging.ConnectorsIntegrationEvents.ConnectorsOfficeMailboxReviewRequiredIntegrationEvent',
  'BuildingBlocks.Messaging.ConnectorsIntegrationEvents.ConnectorsTenantEmailAccountConnectedIntegrationEvent',
  'BuildingBlocks.Messaging.ConnectorsIntegrationEvents.ConnectorsTenantEmailAccountDisconnectedIntegrationEvent',
  'connectors.delivery_report_detected.v1',
  'connectors.mailbox_auth_failed.v1',
  'connectors.mailbox_change_detected.v1',
  'connectors.message_body_fetched.v1',
  'connectors.raw_message_received.v1',
  // Correspondence — Correo enviado por el staff: Tenant (actividad del equipo).
  'correspondence.email.sent.v1',
  // Documents — Generación y guardado de documentos: Billing y Notification.
  'BuildingBlocks.Messaging.DocumentsIntegrationEvents.SaaSReceiptReadyIntegrationEvent',
  'documents.generation.completed',
  'documents.generation.failed',
  'documents.generation.started',
  'documents.stored',
  // Email — Envío de correo: Postmaster y Notification.
  'BuildingBlocks.Messaging.EmailIntegrationEvents.EmailDeliveryFailedIntegrationEvent',
  'BuildingBlocks.Messaging.EmailIntegrationEvents.EmailDeliverySucceededIntegrationEvent',
  'BuildingBlocks.Messaging.EmailIntegrationEvents.EmailSendRequestedIntegrationEvent',
  // Growth — Códigos y referidos: Billing y Subscription.
  'growth.codes.reservation_committed',
  // Pagos — reembolso y chargeback de un pago: los consume Growth (revierte el premio de referido).
  'payments.payment_refunded',
  'payments.chargeback_changed',
  'BuildingBlocks.Messaging.PaymentIntegrationEvents.PaymentRefundedIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentIntegrationEvents.PaymentChargebackChangedIntegrationEvent',
  // Wallet — solicitud y respuesta de crédito/reversa por referencia opaca: Growth (premios de referidos) y Wallet.
  'wallet.credit.requested.v1',
  'wallet.credit.applied.v1',
  // Wallet — saldo bajo y recarga automática: los consume Notification (correo + campanita).
  'wallet.low-balance.v1',
  'wallet.auto-recharge.succeeded.v1',
  'wallet.auto-recharge.paused.v1',
  'wallet.auto-recharge.daily-limit.v1',
  'wallet.price-increase.scheduled.v1',
  'wallet.price-increase.cancelled.v1',
  // Wallet congelado y campaña en pausa por falta de saldo: los consume Notification.
  'wallet.frozen.v1',
  'campaign.schedule_paused_no_funds.v1',
  // Campaña vencida que espera confirmación: lo consume Notification.
  'campaign.schedule_missed.v1',
  // Financial Insights — lote terminado: lo consume Notification (avisos); Communication no hace nada con él.
  'financial.import_batch.completed.v1',
  // Giftcards por correo y aviso de referido: los consume Notification; Communication no hace nada con ellos.
  'growth.giftcards.share_requested',
  'growth.giftcards.share_requested.v1',
  'growth.referrals.attributed',
  'growth.referrals.attributed.v1',
  // Avisos del premio al referidor: los consume Notification.
  'growth.referrals.qualified',
  'growth.referrals.reward_granted',
  'growth.referrals.reward_rejected',
  'growth.referrals.reward_reversed',
  // Referido declarado en el alta: lo consume Growth (atribución); Communication no hace nada con él.
  'auth.onboarding.referral_declared',
  'auth.onboarding.referral_declared.v1',
  // Vínculo de un alta reenviado por Auth: lo consume PaymentApp; Communication no hace nada con él.
  'auth.onboarding.payment_link_replayed',
  'auth.onboarding.payment_link_replayed.v1',
  // Customer — aviso de import terminado o fallido: lo crea solo Notification.
  'BuildingBlocks.Messaging.CustomerIntegrationEvents.CustomerImportFailedIntegrationEvent',
  'BuildingBlocks.Messaging.CustomerIntegrationEvents.CustomersBulkImportedIntegrationEvent',
  // Customer — acuses de "Delete client" (PB-07): los consume Customer. La solicitud la atiende
  // customer-erasure-consumers.ts.
  'customer.erasure_step_completed.v1',
  // Revisión mensual de clientes archivados (PB-14): solo Notification la consume.
  'customer.archived_clients_review_due.v1',
  // Notes — Notas: Customer y CloudStorage.
  'BuildingBlocks.Messaging.NotesIntegrationEvents.NoteAttachmentDetachedIntegrationEvent',
  'BuildingBlocks.Messaging.NotesIntegrationEvents.NoteCreatedIntegrationEvent',
  'BuildingBlocks.Messaging.NotesIntegrationEvents.NoteDeletedIntegrationEvent',
  'BuildingBlocks.Messaging.NotesIntegrationEvents.NoteUpdatedIntegrationEvent',
  // Notification — Pedidos de Notification a Postmaster.
  'notifications.email_provider_feedback_received.v1',
  'notifications.email_send_requested.v1',
  // Payment — Cobros: Billing y Notification.
  'payments.payment_succeeded',
  // PaymentApp — Cobros de la plataforma: Subscription, Wallet y Notification.
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.AddOnCheckoutFailedIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.AddOnCheckoutPaidIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.AddOnRenewalPaymentFailedIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.AddOnRenewalPaymentSucceededIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.OnboardingPaymentFailedIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.OnboardingPaymentSucceededIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SaaSPaymentMethodExpiringSoonIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SaaSPaymentSucceededIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SeatRenewalPaymentFailedIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SeatRenewalPaymentSucceededIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SeatsCheckoutFailedIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SeatsCheckoutPaidIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SubscriptionPlanChangePaymentFailedIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SubscriptionPlanChangePaymentSucceededIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SubscriptionRenewalCheckoutFailedIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SubscriptionRenewalCheckoutPaidIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SubscriptionRenewalPaymentFailedIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SubscriptionRenewalPaymentSucceededIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.WalletTopUpPaymentFailedIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentAppIntegrationEvents.WalletTopUpPaymentSucceededIntegrationEvent',
  // PaymentClient — Cobros de la oficina: Billing y Notification.
  'BuildingBlocks.Messaging.PaymentClientIntegrationEvents.PayoutFailedIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentClientIntegrationEvents.TenantConnectAccountOnboardingRequiredIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentClientIntegrationEvents.TenantConnectAccountRestrictedIntegrationEvent',
  'BuildingBlocks.Messaging.PaymentClientIntegrationEvents.TenantPaymentSucceededIntegrationEvent',
  // PW-13: devolución o disputa en el proveedor; solo la consume Billing.
  'paymentclient.tenant_payment.reversed.v1',
  // Postmaster — Resultado de entrega de correo: Notification y Correspondence.
  'postmaster.correspondence_delivery_feedback.v1',
  'postmaster.email_delivery.bounced.v1',
  'postmaster.email_delivery.complained.v1',
  'postmaster.email_delivery.delivered.v1',
  'postmaster.email_delivery.failed.v1',
  'postmaster.email_delivery.provider_not_configured.v1',
  'postmaster.email_delivery.succeeded.v1',
  'postmaster.email_delivery.suppressed.v1',
  'postmaster.email_engagement.v1',
  // Platform — Auditoría de operadores: la guarda Auth (V2-F2-L02).
  'platform.operator_action.recorded.v1',
  // F1-10 (PC-03): aviso de acceso de TaxOffix a la oficina; lo atiende Notification.
  'platform.taxoffix_access.recorded.v1',
  // Reminder — Recordatorios: Reminder y Notification.
  'BuildingBlocks.Messaging.ReminderIntegrationEvents.ReminderDueIntegrationEvent',
  'BuildingBlocks.Messaging.ReminderIntegrationEvents.ReminderRequestedIntegrationEvent',
  'BuildingBlocks.Messaging.ReminderIntegrationEvents.ReminderTargetClosedIntegrationEvent',
  'BuildingBlocks.Messaging.ReminderIntegrationEvents.ReminderTargetMovedIntegrationEvent',
  // Signature — Firma: Notification y ClientForms. Communication solo avisa lo que tiene campana propia
  // (signature-consumers.ts); signer.invited lo atiende Notification (T7.4.C).
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignatureDocumentReplacedIntegrationEvent',
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignatureDocumentsReadyForSealingIntegrationEvent',
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignaturePlanConstraintsUpdatedIntegrationEvent',
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignaturePreparerAttentionRequiredIntegrationEvent',
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignaturePreparerChangedIntegrationEvent',
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignatureRequestCreatedIntegrationEvent',
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignatureRequestSentIntegrationEvent',
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignatureSettingsUpdatedIntegrationEvent',
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignedDocumentsDeliveryReadyIntegrationEvent',
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignerConsentAcceptedIntegrationEvent',
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignerDocumentViewedIntegrationEvent',
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignerPartialCopyRequestedIntegrationEvent',
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignerPinVerifiedIntegrationEvent',
  'BuildingBlocks.Messaging.SignatureIntegrationEvents.SignerVerificationSucceededIntegrationEvent',
  'signature.request.purged.v1',
  // Envío automático desde un formulario denegado por cuota: Notification.
  'signature.auto_send_blocked_by_quota.v1',
  'signature.signer.invited.v1',
  'signature.request.reminder_due.v1',
  'signature.signer.verification.challenge_issued.v1',
  'signature.document.sealed.v1',
  'signature.request.sealing_completed.v1',
  // Enlaces viejos que ahora vencen (SP-19): Notification.
  'signature.links_expiration_assigned.v1',
  // Sms — Pedido de envío: Sms. Enviado por el staff: Tenant (actividad del equipo).
  'BuildingBlocks.Messaging.SmsIntegrationEvents.SmsSendRequestedIntegrationEvent',
  'sms.message.sent.v1',
  // Subscription — Cobros, renovaciones y asientos: PaymentApp y Notification. Communication toma límites y módulos
  // de entitlements_changed.
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.AddOnActivatedIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.AddOnCancelledIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.AddOnCheckoutCancelledIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.AddOnCheckoutExpiredIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.AddOnRenewalDueIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.PlanChangeUpgradeCancelledIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.PlanChangeUpgradeExpiredIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.RenewalChargeFailedIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.RenewalChargesSupersededIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SeatCheckoutCancelledIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SeatCheckoutExpiredIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SeatRenewalDueIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SeatRenewalUpcomingIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SubscriptionPlanChangeDueIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SubscriptionRenewalCheckoutCancelledIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SubscriptionRenewalCheckoutExpiredIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SubscriptionRenewalDueIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SubscriptionRenewalUpcomingIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SubscriptionSeatReactivatedIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SubscriptionSeatSuspendedIntegrationEvent',
  'subscription.price_change_scheduled.v1',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.TenantBillingPreferenceChangedIntegrationEvent',
  'BuildingBlocks.Messaging.SubscriptionIntegrationEvents.TenantSubscriptionStatusChangedIntegrationEvent',
  // Fin de un descuento de N meses: Notification.
  'subscription.discounts.ending.v1',
  // Resumen de uso de cada dueño de cuota: lo proyecta Subscription; Communication lo publica, no lo consume.
  'subscription.usage_summary_changed.v1',
  // Inv. 08 F3: modo de cada cupo vendible; lo proyecta Subscription. Communication lo publica, no lo consume.
  'subscription.quota_enforcement_mode_changed.v1',
  // D-61: add-on que perdió su requisito; solo lo consume Notification.
  'subscription.addon_prerequisite_lost.v1',
  // Tasks — Tareas y pedidos al cliente: Notification.
  'BuildingBlocks.Messaging.TasksIntegrationEvents.ClientRequestCreatedIntegrationEvent',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.ClientRequestDocumentRejectedIntegrationEvent',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.ClientRequestFulfilledIntegrationEvent',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.TaskAssignedIntegrationEvent',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.TaskAttachmentAddedIntegrationEvent',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.TaskAttachmentDetachedIntegrationEvent',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.TaskAttachmentRejectedIntegrationEvent',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.TaskCancelledIntegrationEvent',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.TaskCompletedIntegrationEvent',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.TaskCreatedIntegrationEvent',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.TaskDueChangedIntegrationEvent',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.TaskOverdueIntegrationEvent',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.TaskReopenedIntegrationEvent',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.TaskUnblockedIntegrationEvent',
  'tasks.series_ended.v1',
  'BuildingBlocks.Messaging.TasksIntegrationEvents.TaskWaitingOnClientIntegrationEvent',
  // Tenant — Estado y perfil de la oficina: Auth, Notification y proyecciones .NET. Communication resuelve el host
  // por Auth (caché corta) y el acceso por entitlements_changed; la zona la proyecta de TenantCreated/TenantUpdated.
  'BuildingBlocks.Messaging.TenantIntegrationEvents.OfficeSecurityCoordinatorVacatedIntegrationEvent',
  'BuildingBlocks.Messaging.TenantIntegrationEvents.OfficeWispReviewDueIntegrationEvent',
  'BuildingBlocks.Messaging.TenantIntegrationEvents.TenantLogoRemovedIntegrationEvent',
  'BuildingBlocks.Messaging.TenantIntegrationEvents.TenantLogoUpdatedIntegrationEvent',
  'BuildingBlocks.Messaging.TenantIntegrationEvents.TenantProfileChangedIntegrationEvent',
  'BuildingBlocks.Messaging.TenantIntegrationEvents.TenantRecordRetentionChangedIntegrationEvent',
  'BuildingBlocks.Messaging.TenantStatusChangedIntegrationEvent',
  // Marca del correo de la oficina: la proyecta Scribe.
  'tenant.email_branding.changed.v1',
  // Retención de oficinas cerradas (V2-F5-L09/L10): el aviso lo consume Notification y el acuse, Tenant. La
  // solicitud de purga la atiende tenant-purge-consumers.ts.
  'tenant.purge_notice_due.v1',
  'tenant.purge_step_completed.v1',
  // CP-11: purga estancada; la atiende Notification (aviso a operadores).
  'tenant.purge_stalled.v1',
  // Plazo y legal hold de Firmas para proteger el PDF firmado (PB-11): CloudStorage.
  'signature.request.retention-changed.v1',
  // Cierre de oficinas canceladas o impagas (CP-03): avisos en Notification, cierre en Tenant.
  'subscription.office_closure_notice_due.v1',
  'subscription.office_closure_due.v1',
  // Pedido de exportacion de una oficina bloqueada o cerrada: avisos en Notification, plazo de cierre en Subscription.
  'auth.office_export_requested.v1',
  'auth.office_export_decided.v1',
  'auth.office_export_state_changed.v1',
  // Wallet — Recarga pendiente: Notification.
  'BuildingBlocks.Messaging.WalletIntegrationEvents.WalletTopUpDueIntegrationEvent',
]);
